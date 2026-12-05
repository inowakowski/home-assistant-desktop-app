using System.Collections.Concurrent;
using System.Globalization;
using HADA.Core.Entities;
using HADA.Core.Models;

namespace HADA.Engine.Matter;

/// <summary>Between what entities report and take, and what devices of their kind do in Matter.</summary>
public sealed partial class MatterEngine
{
    /// <summary>A controller sends several commands for one move of a slider; they are taken together.</summary>
    private static readonly TimeSpan CommandDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// How long after a command the state is said again. An app shows what it asked for at once; if nothing came of
    /// it, as when the user's session is away, it has to be told that the state is still the old one.
    /// </summary>
    private static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(4);

    private readonly ConcurrentDictionary<string, TelemetryEvent> _lastReadings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PendingCommand> _pendingCommands = new(StringComparer.Ordinal);

    // What a dimmer goes back to when it is switched on again.
    private readonly ConcurrentDictionary<string, double> _lastLevels = new(StringComparer.Ordinal);

    /// <summary>Puts a command with those of the last moment for the same device, to be carried out together.</summary>
    private void Collect(string id, FromBridge message)
    {
        var first = new PendingCommand(message.On, message.Level);
        var collected = _pendingCommands.AddOrUpdate(
            id, first, (_, before) => new PendingCommand(message.On ?? before.On, message.Level ?? before.Level));
        if (ReferenceEquals(collected, first) && _stopping is { } source)
        {
            var stopping = source.Token;
            _ = Task.Run(() => CarryOutAsync(id, stopping), CancellationToken.None);
        }
    }

    private async Task CarryOutAsync(string id, CancellationToken stopping)
    {
        try
        {
            await Task.Delay(CommandDelay, stopping).ConfigureAwait(false);
            if (!_pendingCommands.TryRemove(id, out var command))
            {
                return;
            }

            // Checked now, and not only when it was shared: an entity may have been switched off since.
            if (_registry.TryGet(id, out var entity) && IsShared(entity) && entity.Kind.AcceptsCommands())
            {
                foreach (var (target, value) in CommandsFor(entity, command))
                {
                    if (CommandValue.TryNormalize(target, value, out var normalized))
                    {
                        await _bus.PublishAsync(new ActionCommand { ActionId = target.Id, Value = normalized, Origin = Name }, stopping)
                            .ConfigureAwait(false);
                    }
                }
            }
            else
            {
                LogIgnoredCommand(_logger, id);
            }

            await Task.Delay(ConfirmDelay, stopping).ConfigureAwait(false);
            if (!_pendingCommands.ContainsKey(id))
            {
                await SendStateAsync(id, stopping).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The engine is stopping.
        }
    }

    /// <summary>What a controller's wish comes to: the entities to set, and to what.</summary>
    private IEnumerable<(EntityDescriptor Entity, string? Value)> CommandsFor(EntityDescriptor entity, PendingCommand command)
    {
        switch (MatterDevices.KindOf(entity, _sharing.Volume))
        {
            case MatterKind.Button when command.On == true:
                yield return (entity, null);
                break;

            case MatterKind.Outlet when command.On is { } on:
                yield return (entity, BinaryState.From(on));
                break;

            // A speaker that is off is muted, and keeps its volume.
            case MatterKind.Speaker when MuteOf(entity) is { } mute:
                if (command.On is { } audible)
                {
                    yield return (mute, BinaryState.From(!audible));
                }

                if (command.Level is { } volume)
                {
                    yield return (entity, ValueOf(entity, volume));
                }

                break;

            case MatterKind.Light or MatterKind.Dimmer or MatterKind.Speaker when WantedLevel(entity.Id, command) is { } level:
                yield return (entity, ValueOf(entity, level));
                break;
        }
    }

    /// <summary>Off is the lowest there is, and on again what it was before.</summary>
    private double? WantedLevel(string id, PendingCommand command) => command switch
    {
        { On: false } => 0,
        { Level: { } level } => level,
        { On: true } => _lastLevels.TryGetValue(id, out var before) ? before : 1,
        _ => null,
    };

    /// <summary>The switch that mutes what the volume is the volume of, where it may be used.</summary>
    private EntityDescriptor? MuteOf(EntityDescriptor volume) =>
        volume.Id == BuiltInEntityIds.VolumeLevel && _registry.TryGet(BuiltInEntityIds.AudioMute, out var mute) && _filter.IsEnabled(mute)
            ? mute
            : null;

    /// <summary>A level between 0 and 1 as a value of the entity.</summary>
    private static string ValueOf(EntityDescriptor entity, double level)
    {
        var (min, max, step) = (entity.Min ?? 0, entity.Max ?? 100, entity.Step ?? 1);
        var value = min + (Math.Clamp(level, 0, 1) * (max - min));
        if (step > 0)
        {
            value = min + (Math.Round((value - min) / step) * step);
        }

        return Math.Round(Math.Clamp(value, min, max), 6).ToString(CultureInfo.InvariantCulture);
    }

    private async Task OnReadingAsync(TelemetryEvent reading, CancellationToken cancellationToken)
    {
        var id = reading.SensorId;
        _lastReadings[id] = reading;
        if (_registry.TryGet(id, out var entity) && LevelOf(entity, reading.State) is { } level and > 0)
        {
            _lastLevels[id] = level;
        }

        // A wish under way says more about what is to be than what was read before it.
        if (!_pendingCommands.ContainsKey(id))
        {
            await SendStateAsync(id, cancellationToken).ConfigureAwait(false);
        }

        // A speaker shows both how loud it is and whether it is muted.
        if (id == BuiltInEntityIds.AudioMute && _sharing.Volume == MatterVolume.Speaker)
        {
            await SendStateAsync(BuiltInEntityIds.VolumeLevel, cancellationToken).ConfigureAwait(false);
        }

        // A battery shows both its charge level and whether it is charging.
        if (id == BuiltInEntityIds.BatteryCharging)
        {
            await SendStateAsync(BuiltInEntityIds.BatteryLevel, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendStateAsync(string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_devices.TryGetValue(id, out var device) && StateOf(device) is { } state)
            {
                await SendAsync(new StateMessage(id, state)).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>What a device shows; <see langword="null"/> while nothing is known, which leaves it as it is.</summary>
    private BridgeState? StateOf(SharedDevice device)
    {
        if (device.Entity is not { } entity || !_lastReadings.TryGetValue(device.Id, out var reading))
        {
            return null;
        }

        switch (device.Kind)
        {
            case MatterKind.Outlet or MatterKind.Contact or MatterKind.Occupancy:
                return reading.State is BinaryState.On or BinaryState.Off ? new BridgeState(On: reading.State == BinaryState.On) : null;

            case MatterKind.Speaker when LevelOf(entity, reading.State) is { } volume:
                var isMuted = MuteOf(entity) is { } mute && _lastReadings.TryGetValue(mute.Id, out var muted)
                    ? muted.State == BinaryState.On
                    : volume <= 0;
                return new BridgeState(On: !isMuted, Level: volume);

            case MatterKind.Light or MatterKind.Dimmer when LevelOf(entity, reading.State) is { } level:
                return new BridgeState(On: level > 0, Level: level);

            case MatterKind.Battery when TryParse(reading.State) is { } percent:
                bool? charging = device.Id == BuiltInEntityIds.BatteryLevel
                    && _registry.TryGet(BuiltInEntityIds.BatteryCharging, out _)
                    && _lastReadings.TryGetValue(BuiltInEntityIds.BatteryCharging, out var chargingReading)
                    && chargingReading.State is BinaryState.On or BinaryState.Off
                    ? chargingReading.State == BinaryState.On
                    : null;
                return new BridgeState(Value: Math.Clamp(percent, 0, 100), Charging: charging);

            default:
                return Measured(device.Kind, entity.UnitOfMeasurement, reading.State) is { } value ? new BridgeState(Value: value) : null;
        }
    }

    /// <summary>A number entity's value as a level between 0 and 1.</summary>
    private static double? LevelOf(EntityDescriptor entity, string state)
    {
        var (min, max) = (entity.Min ?? 0, entity.Max ?? 100);
        return entity.Kind == EntityKind.Number && max > min && TryParse(state) is { } value
            ? Math.Clamp((value - min) / (max - min), 0, 1)
            : null;
    }

    /// <summary>A reading in the unit Matter wants it in: degrees Celsius, percent, lux, hectopascals.</summary>
    private static double? Measured(MatterKind kind, string? unit, string state) => TryParse(state) is not { } value
        ? null
        : (kind, unit) switch
        {
            (MatterKind.Temperature, "°F") => (value - 32) / 1.8,
            (MatterKind.Temperature, "K") => value - 273.15,
            (MatterKind.Pressure, "kPa") => value * 10,
            (MatterKind.Pressure, "Pa") => value / 100,
            (MatterKind.Temperature or MatterKind.Humidity or MatterKind.Illuminance or MatterKind.Pressure, _) => value,
            _ => null,
        };

    private static double? TryParse(string state) =>
        double.TryParse(state, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private sealed record PendingCommand(bool? On, double? Level);
}
