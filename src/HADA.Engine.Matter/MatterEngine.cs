using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using HADA.Core;
using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HADA.Engine.Matter;

/// <summary>An app, or rather the hub or account behind it, the computer was added to.</summary>
/// <param name="Index">What it is removed by.</param>
/// <param name="VendorId">Whose it is, e.g. 0x6006 for Google.</param>
/// <param name="Label">What it calls itself; often empty.</param>
public sealed record MatterPairedApp(int Index, int VendorId, string Label);

/// <summary>How the engine is doing, with the codes to add the computer to an app with.</summary>
public sealed record MatterEngineStatus(
    IReadOnlyList<MatterPairedApp> Apps,
    DateTimeOffset? PairingOpenUntil = null,
    string? QrCode = null,
    string? ManualCode = null,
    string? Network = null)
{
    // Never let the codes end up in logs through the record's generated ToString.
    public override string ToString() => $"MatterEngineStatus {{ Apps = {Apps.Count} }}";
}

/// <summary>
/// Engine C: Matter. Makes the computer a Matter bridge, which apps such as Google Home, Apple Home and Alexa can
/// connect to directly, without Home Assistant. The protocol itself is spoken by a process of its own, the bridge
/// (<c>src/HADA.Matter</c>), as it listens on the network, which the service does not and must not.
/// </summary>
public sealed partial class MatterEngine : ICommunicationEngine
{
    public const string EngineName = "matter";

    // The window has words for each of these, as Issue_{code}.
    public const string IssueNotIncluded = "matter_not_included";
    public const string IssueNoNetwork = "matter_no_network";
    public const string IssueNoIPv6 = "matter_no_ipv6";
    public const string IssuePublicNetwork = "matter_public_network";
    public const string IssuePortInUse = "matter_port_in_use";
    public const string IssuePortDenied = "matter_port_denied";
    public const string IssueNotPaired = "matter_not_paired";
    public const string IssueFailed = "matter_failed";

    /// <summary>A device whose entity has not been seen for this long is gone, not just late.</summary>
    private static readonly TimeSpan ForgetDevicesAfter = TimeSpan.FromDays(30);

    private const int MaxLogLength = 1000;

    private static readonly TimeSpan MaxRestartDelay = TimeSpan.FromMinutes(5);

    /// <summary>How long the bridge has to say goodbye to the apps and hand over what it wants remembered.</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>A network that changes does so in several steps.</summary>
    private static readonly TimeSpan NetworkDelay = TimeSpan.FromSeconds(5);

    /// <summary>How often to look whether the firewall still keeps the network out; nothing tells when that changes.</summary>
    private static readonly TimeSpan NetworkIssueCheckInterval = TimeSpan.FromSeconds(15);

    /// <summary>How many ticks between fallback network checks while healthy (8 × 15s = 2 minutes).</summary>
    private const int HealthyNetworkCheckTicks = 8;

    private readonly IEventBus _bus;
    private readonly IEntityRegistry _registry;
    private readonly IEntityFilter _filter;
    private readonly MatterOptions _options;
    private readonly MatterSharing _sharing;
    private readonly IMatterStateStore _store;
    private readonly IMatterBridgeLauncher _launcher;
    private readonly Func<string?, LocalNetwork?> _chooseNetwork;
    private readonly Func<LocalNetwork, bool>? _isClosed;
    private readonly ILogger _logger;
    private readonly string _deviceName;

    // Held while the devices, the state or the bridge are changed, so that the bridge hears of changes in their order.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, SharedDevice> _devices = new(StringComparer.Ordinal);
    private MatterState _state = new();
    private IMatterBridge? _bridge;
    private bool _ignoreStorage;

    private CancellationTokenSource? _stopping;
    private CancellationTokenSource? _restart;
    private Task _running = Task.CompletedTask;
    private string? _network;
    private string? _networkKey;
    private volatile MatterEngineStatus _status = new([]);
    private volatile EngineConnectionState _connection;
    private volatile string? _issue;

    /// <param name="chooseNetwork">Finds the network interface to use; tests replace it.</param>
    /// <param name="isClosed">
    /// Whether the system's firewall keeps what is on that network from reaching the bridge, as the installed app's
    /// rule does on a network marked as public; <see langword="null"/> where that cannot be told.
    /// </param>
    public MatterEngine(
        IEventBus bus,
        IEntityRegistry registry,
        IOptions<MatterOptions> options,
        IMatterStateStore store,
        IMatterBridgeLauncher launcher,
        ILogger<MatterEngine> logger,
        IEntityFilter? filter = null,
        Func<string?, LocalNetwork?>? chooseNetwork = null,
        Func<LocalNetwork, bool>? isClosed = null)
    {
        _isClosed = isClosed;
        _bus = bus;
        _registry = registry;
        _options = options.Value;
        _sharing = _options.ToSharing();
        _store = store;
        _launcher = launcher;
        _logger = logger;
        _filter = filter ?? EntityFilter.AllEnabled;
        _chooseNetwork = chooseNetwork ?? LocalNetworks.Choose;
        _deviceName = Shorten(
            string.IsNullOrWhiteSpace(_options.DeviceName) ? Environment.MachineName : _options.DeviceName.Trim(), MatterOptions.MaxNameLength);
    }

    public string Name => EngineName;

    /// <summary>Connected once the bridge is up, so that an app can reach the computer or be given it.</summary>
    public EngineConnectionState State => _connection;

    public string? Issue => _connection == EngineConnectionState.Connected && _issue is null && _status.Apps.Count == 0 ? IssueNotPaired : _issue;

    public MatterEngineStatus Status => _status;

    /// <summary>What a device is called in an app: the computer and the entity, which is all an app's list shows.</summary>
    public static string NameOf(string computer, string entity)
    {
        ArgumentNullException.ThrowIfNull(computer);
        ArgumentNullException.ThrowIfNull(entity);

        // The entity's name is what tells the devices apart, so the computer's is the one that is cut.
        var name = MatterDevices.ShortenName(entity, MatterDevices.MaxNameBytes);
        var room = MatterDevices.MaxNameBytes - Encoding.UTF8.GetByteCount(name) - 1;
        if (room >= 3)
        {
            var prefix = MatterDevices.ShortenName(computer, room);
            if (prefix.Length > 0)
            {
                return $"{prefix} {name}";
            }
        }

        return name;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return Task.CompletedTask;
        }

        if (_stopping is not null)
        {
            throw new InvalidOperationException("The Matter engine is already running.");
        }

        if (!_launcher.IsAvailable)
        {
            _connection = EngineConnectionState.Faulted;
            _issue = IssueNotIncluded;
            LogNotIncluded(_logger);
            return Task.CompletedTask;
        }

        _stopping = new CancellationTokenSource();
        var stopping = _stopping.Token;

        // Subscribed before the bridge starts, so nothing that happens meanwhile is missed.
        var readings = _bus.Subscribe<TelemetryEvent>(
            new EventSubscriptionOptions { Capacity = 256, Backpressure = BackpressureMode.DropOldest });
        var registryChanges = _bus.Subscribe<EntityRegistryChange>();
        var events = _bus.Subscribe<DeviceEvent>(
            new EventSubscriptionOptions { Capacity = 32, Backpressure = BackpressureMode.DropOldest });
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;

        // Not started with the caller's token: the loops end through StopAsync, not when starting is cancelled.
        _running = Task.WhenAll(
            Task.Run(() => KeepRunningAsync(stopping), CancellationToken.None),
            Task.Run(() => WatchNetworkAsync(stopping), CancellationToken.None),
            Task.Run(() => FollowAsync(readings, OnReadingAsync, stopping), CancellationToken.None),
            Task.Run(() => FollowAsync(registryChanges, OnRegistryChangeAsync, stopping), CancellationToken.None),
            Task.Run(() => FollowAsync(events, OnDeviceEventAsync, stopping), CancellationToken.None));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_stopping is null)
        {
            return;
        }

        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        await _stopping.CancelAsync().ConfigureAwait(false);
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        _stopping.Dispose();
        _stopping = null;
        _connection = EngineConnectionState.Disconnected;
        _issue = null;
        _status = new MatterEngineStatus([]);
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    /// <summary>Lets the computer be added to an app for a quarter of an hour. False when the bridge is not running.</summary>
    public Task<bool> OpenPairingAsync(CancellationToken cancellationToken) =>
        TellAsync(new SimpleMessage("openPairing"), cancellationToken);

    public Task<bool> ClosePairingAsync(CancellationToken cancellationToken) =>
        TellAsync(new SimpleMessage("closePairing"), cancellationToken);

    /// <summary>Takes the computer out of an app, which can then not reach it any more.</summary>
    public async Task<bool> RemoveAppAsync(int index, CancellationToken cancellationToken)
    {
        LogRemovingApp(_logger, index);
        return await TellAsync(new RemoveFabricMessage(index), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Takes the computer out of every app, forgets stored Matter state, and restarts with fresh pairing codes.</summary>
    public async Task<bool> ResetAsync(CancellationToken cancellationToken)
    {
        if (_stopping is null)
        {
            return false;
        }

        CancellationTokenSource? restart;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_stopping is null)
            {
                return false;
            }

            LogResetting(_logger);

            // Prevent the dying bridge's final storage flush from re-saving old fabric keys.
            _ignoreStorage = true;
            await SendAsync(new SimpleMessage("reset")).ConfigureAwait(false);
            _bridge = null;
            _store.Save(null);
            _state = new();
            _devices.Clear();
            _status = new MatterEngineStatus([]);
            restart = _restart;
        }
        finally
        {
            _gate.Release();
        }

        if (restart is not null)
        {
            try
            {
                await restart.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // The bridge is already restarting.
            }
        }

        return true;
    }

    private async Task<bool> TellAsync<T>(T message, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _connection == EngineConnectionState.Connected && await SendAsync(message).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Runs the bridge, and again whenever it ended, until the engine is stopped.</summary>
    private async Task KeepRunningAsync(CancellationToken stopping)
    {
        var delay = _options.RestartDelay;
        while (!stopping.IsCancellationRequested)
        {
            using var restart = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            _restart = restart;
            var cameUp = false;
            var changedNetwork = false;
            try
            {
                cameUp = await RunBridgeAsync(restart.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (restart.IsCancellationRequested)
            {
                // Stopped, or to be started anew on another network or after a reset.
                changedNetwork = true;
            }
            catch (Exception ex) when (!stopping.IsCancellationRequested)
            {
                _issue = IssueFailed;
                LogBridgeFailed(_logger, ex.Message);
            }

            if (stopping.IsCancellationRequested)
            {
                break;
            }

            if (changedNetwork)
            {
                continue;
            }

            // A bridge that had come up is started again soon; one that does not come up, ever more seldom.
            _connection = EngineConnectionState.Faulted;
            delay = cameUp ? _options.RestartDelay : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRestartDelay.Ticks));
            try
            {
                await Task.Delay(delay, restart.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped, or the network changed, which is worth trying again for at once.
            }
        }

        _restart = null;
    }

    /// <summary>Runs the bridge until it ends. Returns whether it had come up.</summary>
    private async Task<bool> RunBridgeAsync(CancellationToken cancellationToken)
    {
        _connection = EngineConnectionState.Connecting;
        _issue = null;
        _status = new MatterEngineStatus([]);
        var network = _chooseNetwork(_options.NetworkInterface);
        _network = network?.Name;
        _networkKey = NetworkKeyOf(network);
        if (network is null)
        {
            // Nothing to be announced on. A change of the network starts this again.
            _issue = IssueNoNetwork;
            _connection = EngineConnectionState.Faulted;
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }

        var cameUp = false;
        using var bridge = _launcher.Start();
        using var ended = new CancellationTokenSource();
        using (cancellationToken.Register(() => _ = Task.Run(() => EndAsync(bridge, ended.Token), CancellationToken.None)))
        {
            try
            {
                await IntroduceAsync(bridge, network!, cancellationToken).ConfigureAwait(false);

                // Read to the end also when stopping: what it wants remembered comes last.
                while (await bridge.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (MatterMessages.Parse(line) is { } message)
                    {
                        cameUp |= await HandleAsync(message, network!).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                await ended.CancelAsync().ConfigureAwait(false);
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                _bridge = null;
                _gate.Release();
                _status = _status with { PairingOpenUntil = null, QrCode = null, ManualCode = null };
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // What it said last, such as why it failed, has been taken in; only a bridge that said nothing is a riddle.
        if (_issue is null or IssueNoIPv6 or IssuePublicNetwork)
        {
            _issue = IssueFailed;
            LogBridgeEnded(_logger, bridge.Errors);
        }

        return cameUp;
    }

    /// <summary>Asks the bridge to end, and ends it if it has not in time.</summary>
    /// <param name="ended">Cancelled once it has.</param>
    private async Task EndAsync(IMatterBridge bridge, CancellationToken ended)
    {
        // Not while something is being written to it; unless it does not even read that.
        if (!await _gate.WaitAsync(StopTimeout, CancellationToken.None).ConfigureAwait(false))
        {
            bridge.Kill();
            return;
        }

        _bridge = null;
        bridge.EndInput();
        _gate.Release();
        try
        {
            await Task.Delay(StopTimeout, ended).ConfigureAwait(false);
            bridge.Kill();
        }
        catch (OperationCanceledException)
        {
            // It ended by itself.
        }
    }

    /// <summary>Tells a bridge that was just started who the computer is and which devices it has.</summary>
    private async Task IntroduceAsync(IMatterBridge bridge, LocalNetwork network, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _ignoreStorage = false;
            if (_store.Load() is { } stored && MatterState.IsAllowed(stored.Passcode))
            {
                _state = stored;
            }
            else
            {
                _state = MatterState.Create();
                _store.Save(_state);
            }

            CollectDevices();
            var version = typeof(MatterEngine).Assembly.GetName().Version ?? new Version(1, 0, 0);
            var start = new StartMessage(
                _deviceName,
                _state.SerialNumber,
                _state.UniqueId,
                _options.Port,
                network.Name,
                _state.Passcode,
                _state.Discriminator,
                (version.Major * 10000) + (version.Minor * 100) + version.Build,
                version.ToString(3),
                _state.Storage,
                [.. _devices.Values.Select(Describe)]);
            await bridge.WriteLineAsync(MatterMessages.Serialize(start), cancellationToken).ConfigureAwait(false);
            _bridge = bridge;
            RememberDevices();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The entities that are shared, and the devices of last time whose entities are not there yet.</summary>
    private void CollectDevices()
    {
        _devices.Clear();
        foreach (var entity in _registry.Entities.Where(IsShared))
        {
            _devices[entity.Id] = DeviceOf(entity);
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var (id, known) in _state.Devices)
        {
            // One that is there, and not shared any more, was switched off and goes.
            var isLate = !_registry.TryGet(id, out _) && now - known.SeenAt < ForgetDevicesAfter;
            if (isLate && IsStillWanted(id, known.Kind) && !_devices.ContainsKey(id))
            {
                _devices[id] = new SharedDevice(id, known.Name, known.Kind, Entity: null);
            }
        }
    }

    private SharedDevice DeviceOf(EntityDescriptor entity) =>
        new(entity.Id, NameOf(_deviceName, entity.Name), MatterDevices.KindOf(entity, _sharing.Volume), entity);

    private bool IsShared(EntityDescriptor entity) => _filter.IsEnabled(entity) && MatterDevices.IsShared(entity, _sharing);

    /// <summary>
    /// Whether a device whose entity is not there would be shared if it were. Told by its kind alone, where the entity
    /// itself would say more; it is put right once the entity is there.
    /// </summary>
    private bool IsStillWanted(string id, MatterKind kind) =>
        !_sharing.IsExcluded(id)
        && kind switch
        {
            MatterKind.None => false,
            MatterKind.Outlet or MatterKind.Light or MatterKind.Dimmer or MatterKind.Speaker => _sharing.Controls,
            MatterKind.Button => MatterDevices.IsPowerButton(id) ? _sharing.PowerButtons : _sharing.Buttons,
            MatterKind.Press => _sharing.QuickActions,
            MatterKind.Battery => _sharing.Sensors,
            _ => _sharing.Sensors,
        };

    private void RememberDevices()
    {
        var now = DateTimeOffset.UtcNow;
        var known = _devices.Values.ToImmutableDictionary(
            device => device.Id,
            device => device.Entity is null && _state.Devices.TryGetValue(device.Id, out var before)
                ? before
                : new MatterKnownDevice(device.Name, device.Kind, now),
            StringComparer.Ordinal);

        // Written when the devices are others; when they were last seen matters to the day only.
        var changed = known.Count != _state.Devices.Count
            || known.Any(device => !_state.Devices.TryGetValue(device.Key, out var before)
                || before.Name != device.Value.Name
                || before.Kind != device.Value.Kind
                || device.Value.SeenAt - before.SeenAt > TimeSpan.FromDays(1));
        if (changed)
        {
            _state = _state with { Devices = known };
            _store.Save(_state);
        }
    }

    /// <summary>Takes in what the bridge says. Returns whether it says that it is up.</summary>
    private async Task<bool> HandleAsync(FromBridge message, LocalNetwork network)
    {
        switch (message.Type)
        {
            case "ready":
                _status = _status with { QrCode = message.QrCode, ManualCode = message.ManualCode, Network = network.Name };
                _issue = IssueOf(network);
                _connection = EngineConnectionState.Connected;
                LogReady(_logger, network.Name, _options.Port, _devices.Count);
                return true;

            case "status":
                var apps = (message.Fabrics ?? [])
                    .Select(fabric => new MatterPairedApp(fabric.Index, fabric.VendorId, fabric.Label ?? string.Empty))
                    .ToArray();
                if (apps.Length != _status.Apps.Count)
                {
                    LogApps(_logger, apps.Length);
                }

                _status = _status with { Apps = apps, PairingOpenUntil = message.PairingOpenUntil };
                break;

            // Of something there is, so that what is waiting to be carried out has an end.
            case "command" when message.Id is { } id:
                if (_registry.TryGet(id, out _))
                {
                    Collect(id, message);
                }

                break;

            case "storage" when message.Data is { } data:
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    if (!_ignoreStorage)
                    {
                        _state = _state with { Storage = data };
                        _store.Save(_state);
                    }
                }
                finally
                {
                    _gate.Release();
                }

                break;

            case "failed":
                _issue = message.Code switch
                {
                    "port_in_use" => IssuePortInUse,
                    "port_denied" => IssuePortDenied,
                    _ => IssueFailed,
                };
                var reason = Shorten(message.Text ?? string.Empty, MaxLogLength);
                LogBridgeFailed(_logger, reason);
                break;

            case "log" when message.Text is { } text:
                var shortened = Shorten(text, MaxLogLength);
                var level = message.Severity switch
                {
                    "error" or "warning" => LogLevel.Warning,
                    "info" => LogLevel.Information,
                    _ => LogLevel.Debug,
                };
                LogBridgeLine(_logger, level, shortened);
                break;
        }

        return false;
    }

    /// <summary>Hands everything of a subscription on, one after another, until the engine is stopped.</summary>
    private async Task FollowAsync<T>(IEventSubscription<T> subscription, Func<T, CancellationToken, Task> handle, CancellationToken stopping)
    {
        await using (subscription.ConfigureAwait(false))
        {
            try
            {
                await foreach (var item in subscription.ReadAllAsync(stopping).ConfigureAwait(false))
                {
                    try
                    {
                        await handle(item, stopping).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        LogEventFailed(_logger, ex, typeof(T).Name);
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // The engine is stopping.
            }
        }
    }

    private async Task OnRegistryChangeAsync(EntityRegistryChange change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Before the bridge runs there is nobody to tell: it is told of everything when it starts.
            if (_bridge is not null)
            {
                await ApplyAsync(change).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ApplyAsync(EntityRegistryChange change)
    {
        var entity = change.Entity;
        switch (change)
        {
            case EntityRegistered when IsShared(entity):
                var device = DeviceOf(entity);
                _devices[entity.Id] = device;
                await SendAsync(new EntityMessage(Describe(device))).ConfigureAwait(false);
                RememberDevices();
                break;

            // Not shared, or not any more.
            case EntityRegistered or EntityUnregistered when _devices.Remove(entity.Id):
                _lastReadings.TryRemove(entity.Id, out _);
                await SendAsync(new RemoveMessage(entity.Id)).ConfigureAwait(false);
                RememberDevices();
                break;

            case EntityAvailabilityChanged availability when _devices.ContainsKey(entity.Id):
                await SendAsync(new StateMessage(entity.Id, Reachable: availability.IsAvailable)).ConfigureAwait(false);
                break;
        }
    }

    private async Task OnDeviceEventAsync(DeviceEvent deviceEvent, CancellationToken cancellationToken)
    {
        if (deviceEvent.Name != DeviceEvent.QuickAction || !deviceEvent.IsFor(Name))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_devices.TryGetValue(deviceEvent.Value, out var device) && device.Kind == MatterKind.Press)
            {
                await SendAsync(new PressMessage(device.Id)).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Called with <see cref="_gate"/> held. False when there is no bridge to hear it.</summary>
    private async Task<bool> SendAsync<T>(T message)
    {
        if (_bridge is not { } bridge)
        {
            return false;
        }

        try
        {
            await bridge.WriteLineAsync(MatterMessages.Serialize(message), CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The bridge is ending; the next one is told of everything when it starts.
            return false;
        }
    }

    private BridgeEntity Describe(SharedDevice device) => new(
        device.Id,
        device.Kind.ToString().ToLowerInvariant(),
        device.Name,
        UniqueIdOf(device),
        StateOf(device),
        device.Entity is not null && _registry.IsAvailable(device.Id));

    /// <summary>What an app knows the device by, the same for as long as the computer's own id is.</summary>
    private string UniqueIdOf(SharedDevice device)
    {
        var suffix = (device.Id == BuiltInEntityIds.VolumeLevel && device.Kind == MatterKind.Dimmer)
            || (device.Id == BuiltInEntityIds.ScreenBrightness && device.Kind == MatterKind.Light)
            ? $"/{device.Kind.ToString().ToLowerInvariant()}"
            : string.Empty;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{_state.UniqueId}/{device.Id}{suffix}")).AsSpan(0, 16));
    }

    /// <summary>Cuts a string to at most <paramref name="maxBytes"/> UTF-8 bytes without splitting a Unicode scalar value.</summary>
    private static string Shorten(string name, int maxBytes) => MatterDevices.ShortenName(name, maxBytes);

    private static string? NetworkKeyOf(LocalNetwork? network) =>
        network is null ? null : $"{network.Name}|{network.Addresses}";

    private string? IssueOf(LocalNetwork network) =>
        !network.HasIPv6 ? IssueNoIPv6 : _isClosed?.Invoke(network) == true ? IssuePublicNetwork : null;

    /// <summary>Checks whether the chosen network interface or its IP addresses changed, restarting the bridge if so.</summary>
    public async Task CheckNetworkAsync()
    {
        if (_stopping is null)
        {
            return;
        }

        var network = _chooseNetwork(_options.NetworkInterface);
        if (NetworkKeyOf(network) != _networkKey)
        {
            if (_restart is { } restart)
            {
                LogNetworkChanged(_logger);
                try
                {
                    await restart.CancelAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // The bridge is already restarting.
                }
            }

            return;
        }

        // Only what is wrong with the network is looked at here; a bridge that failed says so itself.
        if (network is not null && _connection == EngineConnectionState.Connected && network.Name == _network)
        {
            _issue = IssueOf(network);
        }
    }

    private async Task WatchNetworkAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(NetworkIssueCheckInterval);
        var ticksSinceCheck = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false))
            {
                ticksSinceCheck++;
                if (_issue is IssuePublicNetwork or IssueNoIPv6 || ticksSinceCheck >= HealthyNetworkCheckTicks)
                {
                    ticksSinceCheck = 0;
                    try
                    {
                        await CheckNetworkAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!stopping.IsCancellationRequested)
                    {
                        LogEventFailed(_logger, ex, "NetworkCheck");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The engine is stopping.
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (_stopping is not { } source)
        {
            return;
        }

        var stopping = source.Token;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Task.Delay(NetworkDelay, stopping).ConfigureAwait(false);
                    await CheckNetworkAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                {
                    // The engine is stopping, or the bridge is being started again already.
                }
                catch (Exception ex) when (!stopping.IsCancellationRequested)
                {
                    LogEventFailed(_logger, ex, "NetworkChanged");
                }
            },
            CancellationToken.None);
    }

    /// <param name="Entity"><see langword="null"/> while it is only known from last time.</param>
    private sealed record SharedDevice(string Id, string Name, MatterKind Kind, EntityDescriptor? Entity);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Matter is switched on, but this copy of HADA came without the Matter bridge.")]
    private static partial void LogNotIncluded(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The Matter bridge is up on '{Network}', port {Port}, with {Count} devices.")]
    private static partial void LogReady(ILogger logger, string network, int port, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "The computer is now in {Count} apps through Matter.")]
    private static partial void LogApps(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removing the computer from Matter app {Index}.")]
    private static partial void LogRemovingApp(ILogger logger, int index);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Matter bridge failed: {Reason}")]
    private static partial void LogBridgeFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Matter bridge ended by itself. {Errors}")]
    private static partial void LogBridgeEnded(ILogger logger, string errors);

    [LoggerMessage(Message = "Matter: {Text}")]
    private static partial void LogBridgeLine(ILogger logger, LogLevel level, string text);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored a Matter command for '{EntityId}', which is not shared or takes none.")]
    private static partial void LogIgnoredCommand(ILogger logger, string entityId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The network changed; starting the Matter bridge on the one there is now.")]
    private static partial void LogNetworkChanged(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Resetting Matter: leaving every paired app, clearing stored state, and restarting with new pairing codes.")]
    private static partial void LogResetting(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Handling a {EventType} event for Matter failed.")]
    private static partial void LogEventFailed(ILogger logger, Exception exception, string eventType);
}
