using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using HADA.Core;
using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Core.Messaging;
using HADA.Core.Models;
using HADA.Engine.Matter;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HADA.Tests.Matter;

/// <summary>The engine against a pretended bridge. The bridge itself is tested with a Matter controller, in src/HADA.Matter/test.</summary>
public sealed class MatterEngineTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly ChannelEventBus _bus = new();
    private readonly EntityRegistry _registry;
    private readonly InMemoryMatterStateStore _store = new();
    private readonly FakeLauncher _launcher = new();
    private readonly MatterOptions _options = new() { Enabled = true, DeviceName = "desk", RestartDelay = TimeSpan.FromMilliseconds(20) };
    private readonly IEventSubscription<ActionCommand> _commands;
    private LocalNetwork? _network = new("Wi-Fi", "A wireless adapter", IsWired: false, HasIPv6: true);
    private MatterEngine? _engine;

    public MatterEngineTests()
    {
        _registry = new EntityRegistry(_bus);
        _commands = _bus.Subscribe<ActionCommand>();
    }

    private FakeBridge Bridge => _launcher.Started.Last();

    public async ValueTask DisposeAsync()
    {
        if (_engine is not null)
        {
            await _engine.DisposeAsync();
        }

        await _commands.DisposeAsync();
        await _bus.DisposeAsync();
    }

    [Fact]
    public async Task Is_not_started_unless_it_was_switched_on()
    {
        _options.Enabled = false;
        await StartAsync(waitForBridge: false);

        Assert.Empty(_launcher.Started);
        Assert.Equal(EngineConnectionState.Disconnected, _engine!.State);
        Assert.False(await _engine.OpenPairingAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Says_so_when_this_copy_came_without_the_bridge()
    {
        _launcher.IsAvailable = false;
        await StartAsync(waitForBridge: false);

        Assert.Equal(EngineConnectionState.Faulted, _engine!.State);
        Assert.Equal(MatterEngine.IssueNotIncluded, _engine.Issue);
    }

    [Fact]
    public async Task Tells_the_bridge_who_the_computer_is_and_what_it_shares()
    {
        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        await RegisterAsync("cpu_load", EntityKind.Sensor, "CPU load", unit: "%");
        await RegisterAsync("shutdown", EntityKind.Button, "Shut down");
        await StartAsync();

        var start = await Bridge.NextAsync("start");

        Assert.Equal("desk", start.GetProperty("name").GetString());
        Assert.Equal("Wi-Fi", start.GetProperty("networkInterface").GetString());
        Assert.Equal(5540, start.GetProperty("port").GetInt32());
        Assert.True(MatterState.IsAllowed(start.GetProperty("passcode").GetInt32()));
        var entity = Assert.Single(start.GetProperty("entities").EnumerateArray().ToList());
        Assert.Equal("audio_mute", entity.GetProperty("id").GetString());
        Assert.Equal("outlet", entity.GetProperty("kind").GetString());
        Assert.Equal("desk Mute", entity.GetProperty("name").GetString());
        Assert.Equal(32, entity.GetProperty("uniqueId").GetString()!.Length);
        Assert.True(entity.GetProperty("reachable").GetBoolean());
    }

    [Fact]
    public async Task Keeps_its_codes_and_what_the_bridge_remembers_between_runs()
    {
        await StartAsync();
        var first = await Bridge.NextAsync("start");
        Bridge.Say(new { type = "storage", data = "keys" });
        await WaitUntilAsync(() => _store.Load()?.Storage == "keys");
        await _engine!.DisposeAsync();

        await StartAsync();
        var second = await Bridge.NextAsync("start");

        Assert.Equal(first.GetProperty("passcode").GetInt32(), second.GetProperty("passcode").GetInt32());
        Assert.Equal(first.GetProperty("discriminator").GetInt32(), second.GetProperty("discriminator").GetInt32());
        Assert.Equal(first.GetProperty("serialNumber").GetString(), second.GetProperty("serialNumber").GetString());
        Assert.Equal("said last", second.GetProperty("storage").GetString());
    }

    [Fact]
    public async Task Is_connected_once_the_bridge_is_up_and_says_when_it_is_in_no_app()
    {
        await StartAsync();
        Assert.Equal(EngineConnectionState.Connecting, _engine!.State);

        Bridge.Say(new { type = "ready", qrCode = "MT:ABC", manualCode = "34970112332" });
        await WaitUntilAsync(() => _engine.State == EngineConnectionState.Connected);
        Assert.Equal(MatterEngine.IssueNotPaired, _engine.Issue);
        Assert.Equal("MT:ABC", _engine.Status.QrCode);

        Bridge.Say(new { type = "status", fabrics = new[] { new { index = 1, vendorId = 0x6006, label = "Home" } } });
        await WaitUntilAsync(() => _engine.Status.Apps.Count == 1);
        Assert.Null(_engine.Issue);
        Assert.Equal(new MatterPairedApp(1, 0x6006, "Home"), _engine.Status.Apps[0]);
    }

    [Fact]
    public async Task Is_opened_for_an_app_only_when_asked_to()
    {
        await StartReadyAsync();

        Assert.True(await _engine!.OpenPairingAsync(CancellationToken.None));
        await Bridge.NextAsync("openPairing");
        var until = DateTimeOffset.UtcNow.AddMinutes(15);
        Bridge.Say(new { type = "status", fabrics = Array.Empty<object>(), pairingOpenUntil = until });
        await WaitUntilAsync(() => _engine.Status.PairingOpenUntil == until);

        Assert.True(await _engine.ClosePairingAsync(CancellationToken.None));
        await Bridge.NextAsync("closePairing");
        Assert.True(await _engine.RemoveAppAsync(3, CancellationToken.None));
        Assert.Equal(3, (await Bridge.NextAsync("removeFabric")).GetProperty("index").GetInt32());
    }

    [Fact]
    public async Task A_switch_is_set_as_the_app_wants_it()
    {
        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        await StartReadyAsync();

        Bridge.Say(new { type = "command", id = "audio_mute", on = true });

        var command = await NextCommandAsync();
        Assert.Equal(("audio_mute", "on", "matter"), (command.ActionId, command.Value, command.Origin));
    }

    [Fact]
    public async Task A_button_is_pressed_by_switching_it_on_and_by_nothing_else()
    {
        await RegisterAsync("lock_screen", EntityKind.Button, "Lock");
        await StartReadyAsync();

        Bridge.Say(new { type = "command", id = "lock_screen", on = false });
        await Task.Delay(400);
        Bridge.Say(new { type = "command", id = "lock_screen", on = true });

        var command = await NextCommandAsync();
        Assert.Equal(("lock_screen", null), (command.ActionId, command.Value));
        Assert.False(_commands.TryRead(out _));
    }

    [Fact]
    public async Task A_move_of_a_slider_is_carried_out_once()
    {
        await RegisterNumberAsync("screen_brightness");
        await StartReadyAsync();

        foreach (var level in (double[])[0.1, 0.2, 0.3, 0.5])
        {
            Bridge.Say(new { type = "command", id = "screen_brightness", level });
        }

        Assert.Equal("50", (await NextCommandAsync()).Value);
        await Task.Delay(300);
        Assert.False(_commands.TryRead(out _));
    }

    [Fact]
    public async Task A_dimmer_switched_off_and_on_comes_back_to_where_it_was()
    {
        await RegisterNumberAsync("screen_brightness");
        await StartReadyAsync();
        await ReportAsync("screen_brightness", "70");
        await Bridge.NextAsync("state");

        Bridge.Say(new { type = "command", id = "screen_brightness", on = false });
        Assert.Equal("0", (await NextCommandAsync()).Value);
        await ReportAsync("screen_brightness", "0");
        Bridge.Say(new { type = "command", id = "screen_brightness", on = true });
        Assert.Equal("70", (await NextCommandAsync()).Value);
    }

    [Fact]
    public async Task A_speaker_that_is_off_is_muted_and_keeps_its_volume()
    {
        await RegisterNumberAsync("volume_level");
        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        await StartReadyAsync();

        Bridge.Say(new { type = "command", id = "volume_level", on = false });
        var mute = await NextCommandAsync();
        Assert.Equal(("audio_mute", "on"), (mute.ActionId, mute.Value));

        await ReportAsync("volume_level", "40");
        await ReportAsync("audio_mute", "on");
        await WaitForStateAsync("volume_level", state => state.GetProperty("on").GetBoolean() == false && Math.Abs(state.GetProperty("level").GetDouble() - 0.4) < 0.001);

        await ReportAsync("audio_mute", "off");
        await WaitForStateAsync("volume_level", state => state.GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task Without_a_mute_switch_a_speaker_that_is_off_is_silent()
    {
        await RegisterNumberAsync("volume_level");
        await StartReadyAsync();
        await ReportAsync("volume_level", "35");
        await Bridge.NextAsync("state");

        Bridge.Say(new { type = "command", id = "volume_level", on = false });
        Assert.Equal("0", (await NextCommandAsync()).Value);
        await ReportAsync("volume_level", "0");
        Bridge.Say(new { type = "command", id = "volume_level", on = true });
        Assert.Equal("35", (await NextCommandAsync()).Value);
    }

    [Theory]
    [InlineData("shutdown", EntityKind.Button)]
    [InlineData("lid_open", EntityKind.BinarySensor)]
    [InlineData("never_heard_of", null)]
    public async Task Nothing_but_what_is_shared_and_takes_commands_can_be_commanded(string id, EntityKind? kind)
    {
        if (kind is { } registered)
        {
            await RegisterAsync(id, registered, id);
        }

        await StartReadyAsync();

        Bridge.Say(new { type = "command", id, on = true });
        Bridge.Say("not a message at all");
        Bridge.Say(new { type = "unheard_of" });
        await Task.Delay(400);

        Assert.False(_commands.TryRead(out _));
    }

    [Fact]
    public async Task An_entity_that_is_switched_off_is_not_shared()
    {
        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        await StartAsync(new EntityFilter(["audio_mute"], []));

        Assert.Empty((await Bridge.NextAsync("start")).GetProperty("entities").EnumerateArray());
    }

    [Theory]
    [InlineData("temperature", "°C", "21.5", 21.5)]
    [InlineData("temperature", "°F", "212", 100)]
    [InlineData("pressure", "kPa", "101.3", 1013)]
    public async Task Readings_are_told_in_the_units_of_matter(string deviceClass, string unit, string state, double expected)
    {
        await RegisterAsync("room", EntityKind.Sensor, "Room", deviceClass, unit);
        await StartReadyAsync();

        await ReportAsync("room", state);

        await WaitForStateAsync("room", told => Math.Abs(told.GetProperty("value").GetDouble() - expected) < 0.0001);
    }

    [Fact]
    public async Task Readings_from_before_the_bridge_started_reach_it()
    {
        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        _launcher.Hold();
        await StartAsync(waitForBridge: false);
        await ReportAsync("audio_mute", "on");
        await Task.Delay(100);
        _launcher.Release();
        await WaitUntilAsync(() => !_launcher.Started.IsEmpty);

        // Usually with the device. On a busy machine the engine may take the reading in only after it described the
        // device, and then tells it right after.
        var start = await Bridge.NextAsync("start");
        var told = start.GetProperty("entities")[0].TryGetProperty("state", out var state)
            ? state
            : (await Bridge.NextAsync("state")).GetProperty("state");
        Assert.True(told.GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task Entities_come_go_and_are_away_while_it_runs()
    {
        await StartReadyAsync();

        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        Assert.Equal("audio_mute", (await Bridge.NextAsync("entity")).GetProperty("entity").GetProperty("id").GetString());
        await _registry.SetAvailabilityAsync("audio_mute", false);
        Assert.False((await Bridge.NextAsync("state")).GetProperty("reachable").GetBoolean());
        await _registry.SetAvailabilityAsync("audio_mute", true);
        Assert.True((await Bridge.NextAsync("state")).GetProperty("reachable").GetBoolean());
        await _registry.UnregisterAsync("audio_mute");
        Assert.Equal("audio_mute", (await Bridge.NextAsync("remove")).GetProperty("id").GetString());
        await WaitUntilAsync(() => _store.Load()!.Devices.Count == 0);
    }

    /// <summary>An app that finds a device gone forgets its name and room, so one whose source is late is kept.</summary>
    [Fact]
    public async Task A_device_of_last_time_is_there_unreachable_until_its_entity_is()
    {
        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        await StartReadyAsync();
        await _engine!.DisposeAsync();
        await _registry.UnregisterAsync("audio_mute");

        await StartAsync();
        var known = Assert.Single((await Bridge.NextAsync("start")).GetProperty("entities").EnumerateArray().ToList());
        Assert.Equal("audio_mute", known.GetProperty("id").GetString());
        Assert.Equal("desk Mute", known.GetProperty("name").GetString());
        Assert.False(known.GetProperty("reachable").GetBoolean());

        Bridge.Say(new { type = "command", id = "audio_mute", on = true });
        await Task.Delay(300);
        Assert.False(_commands.TryRead(out _));

        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        Assert.True((await Bridge.NextAsync("entity")).GetProperty("entity").GetProperty("reachable").GetBoolean());
    }

    [Fact]
    public async Task A_device_not_seen_for_a_month_is_gone()
    {
        _store.Save(MatterState.Create() with
        {
            Devices = new Dictionary<string, MatterKnownDevice>
            {
                ["old"] = new("desk Old", MatterKind.Outlet, DateTimeOffset.UtcNow.AddDays(-31)),
                ["late"] = new("desk Late", MatterKind.Outlet, DateTimeOffset.UtcNow.AddDays(-29)),
                ["shutdown"] = new("desk Shut down", MatterKind.Button, DateTimeOffset.UtcNow),
            },
        });

        await StartAsync();

        var known = Assert.Single((await Bridge.NextAsync("start")).GetProperty("entities").EnumerateArray().ToList());
        Assert.Equal("late", known.GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_quick_action_is_passed_on_as_a_press()
    {
        await RegisterAsync("quick", EntityKind.Trigger, "Quick");
        await StartReadyAsync();

        await _bus.PublishAsync(new DeviceEvent { Name = DeviceEvent.NotificationAction, Value = "quick" });
        await _bus.PublishAsync(new DeviceEvent { Name = DeviceEvent.QuickAction, Value = "quick", Target = "mqtt" });
        await _bus.PublishAsync(new DeviceEvent { Name = DeviceEvent.QuickAction, Value = "quick" });

        Assert.Equal("quick", (await Bridge.NextAsync("press")).GetProperty("id").GetString());
        Assert.Equal(0, Bridge.Pending("press"));
    }

    [Fact]
    public async Task A_bridge_that_ended_is_started_again()
    {
        await StartReadyAsync();
        var first = Bridge;

        first.End();

        await WaitUntilAsync(() => _launcher.Started.Count == 2);
        Assert.True(first.IsDisposed);
        await Bridge.NextAsync("start");
    }

    [Theory]
    [InlineData("port_in_use", MatterEngine.IssuePortInUse)]
    [InlineData("port_denied", MatterEngine.IssuePortDenied)]
    [InlineData("failed", MatterEngine.IssueFailed)]
    public async Task Says_why_it_does_not_work(string code, string issue)
    {
        _options.RestartDelay = TimeSpan.FromMinutes(5);
        await StartAsync();

        Bridge.Say(new { type = "failed", code, text = "no" });
        Bridge.End();

        await WaitUntilAsync(() => _engine!.State == EngineConnectionState.Faulted);
        Assert.Equal(issue, _engine!.Issue);
    }

    [Fact]
    public async Task Does_not_start_without_a_network_to_be_announced_on()
    {
        _network = null;
        await StartAsync(waitForBridge: false);

        await WaitUntilAsync(() => _engine!.Issue == MatterEngine.IssueNoNetwork);
        Assert.Equal(EngineConnectionState.Faulted, _engine!.State);
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public async Task Says_so_when_the_network_has_no_ipv6()
    {
        _network = _network! with { HasIPv6 = false };
        await StartReadyAsync();

        Assert.Equal(MatterEngine.IssueNoIPv6, _engine!.Issue);
    }

    [Fact]
    public async Task Says_so_when_the_firewall_keeps_the_network_out()
    {
        _engine = new MatterEngine(
            _bus, _registry, Options.Create(_options), _store, _launcher, NullLogger<MatterEngine>.Instance, null, _ => _network, network => network.Name == "Wi-Fi");
        await _engine.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => !_launcher.Started.IsEmpty);

        Bridge.Say(new { type = "ready", qrCode = "MT:ABC", manualCode = "34970112332" });

        await WaitUntilAsync(() => _engine.Issue == MatterEngine.IssuePublicNetwork);
        Assert.Equal(EngineConnectionState.Connected, _engine.State);
    }

    [Fact]
    public async Task A_light_reports_state_and_takes_on_off_and_level_commands()
    {
        await RegisterNumberAsync("screen_brightness");
        await StartAsync();

        var entity = Assert.Single((await Bridge.NextAsync("start")).GetProperty("entities").EnumerateArray().ToList());
        Assert.Equal("light", entity.GetProperty("kind").GetString());

        Bridge.Say(new { type = "ready", qrCode = "MT:ABC", manualCode = "34970112332" });
        await WaitUntilAsync(() => _engine!.State == EngineConnectionState.Connected);

        await ReportAsync("screen_brightness", "60");
        await WaitForStateAsync("screen_brightness", state => state.GetProperty("on").GetBoolean() && Math.Abs(state.GetProperty("level").GetDouble() - 0.6) < 0.001);

        Bridge.Say(new { type = "command", id = "screen_brightness", on = false });
        Assert.Equal("0", (await NextCommandAsync()).Value);
        await ReportAsync("screen_brightness", "0");
        await WaitForStateAsync("screen_brightness", state => !state.GetProperty("on").GetBoolean() && Math.Abs(state.GetProperty("level").GetDouble()) < 0.001);

        Bridge.Say(new { type = "command", id = "screen_brightness", on = true });
        Assert.Equal("60", (await NextCommandAsync()).Value);
    }

    [Fact]
    public async Task Volume_gets_a_different_unique_id_when_switched_between_speaker_and_dimmer()
    {
        await RegisterNumberAsync("volume_level");
        await StartAsync();
        var asSpeaker = Assert.Single((await Bridge.NextAsync("start")).GetProperty("entities").EnumerateArray().ToList());
        await _engine!.DisposeAsync();

        _options.Volume = MatterVolume.Dimmer;
        await StartAsync();
        var asDimmer = Assert.Single((await Bridge.NextAsync("start")).GetProperty("entities").EnumerateArray().ToList());

        Assert.Equal("speaker", asSpeaker.GetProperty("kind").GetString());
        Assert.Equal("dimmer", asDimmer.GetProperty("kind").GetString());
        Assert.NotEqual(asSpeaker.GetProperty("uniqueId").GetString(), asDimmer.GetProperty("uniqueId").GetString());
    }

    [Fact]
    public async Task A_battery_reports_charge_level_and_charging_state()
    {
        await RegisterAsync("battery_level", EntityKind.Sensor, "Battery", "battery", "%");
        await RegisterAsync("battery_charging", EntityKind.BinarySensor, "Battery charging", "battery_charging");
        await StartAsync();

        var start = await Bridge.NextAsync("start");
        var battery = start.GetProperty("entities").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "battery_level");
        Assert.Equal("battery", battery.GetProperty("kind").GetString());

        Bridge.Say(new { type = "ready", qrCode = "MT:ABC", manualCode = "34970112332" });
        await WaitUntilAsync(() => _engine!.State == EngineConnectionState.Connected);

        await ReportAsync("battery_level", "82");
        await WaitForStateAsync("battery_level", state =>
            Math.Abs(state.GetProperty("value").GetDouble() - 82) < 0.001 && !state.TryGetProperty("charging", out _));

        await ReportAsync("battery_charging", "on");
        await WaitForStateAsync("battery_level", state =>
            Math.Abs(state.GetProperty("value").GetDouble() - 82) < 0.001 && state.GetProperty("charging").GetBoolean());

        await ReportAsync("battery_charging", "off");
        await WaitForStateAsync("battery_level", state =>
            Math.Abs(state.GetProperty("value").GetDouble() - 82) < 0.001 && !state.GetProperty("charging").GetBoolean());
    }

    [Fact]
    public async Task Excluded_entities_are_skipped_even_if_enabled_or_remembered()
    {
        _store.Save(MatterState.Create() with
        {
            Devices = new Dictionary<string, MatterKnownDevice>
            {
                ["late_excluded"] = new("desk Late", MatterKind.Outlet, DateTimeOffset.UtcNow),
            },
        });
        _options.ExcludedEntities = ["audio_mute", "late_excluded"];
        await RegisterAsync("audio_mute", EntityKind.Switch, "Mute");
        await RegisterAsync("lock_screen", EntityKind.Button, "Lock");
        await StartAsync();

        var entity = Assert.Single((await Bridge.NextAsync("start")).GetProperty("entities").EnumerateArray().ToList());
        Assert.Equal("lock_screen", entity.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Reset_leaves_apps_clears_state_without_old_storage_overwriting_it_and_restarts_fresh()
    {
        await StartReadyAsync();
        var first = Bridge;
        var initialState = _store.Load()!;
        first.Say(new { type = "storage", data = "keys" });
        first.Say(new { type = "status", fabrics = new[] { new { index = 1, vendorId = 0x6006, label = "Home" } } });
        await WaitUntilAsync(() => _store.Load()?.Storage == "keys" && _engine!.Status.Apps.Count == 1);

        Assert.True(await _engine!.ResetAsync(CancellationToken.None));

        await first.NextAsync("reset");
        await WaitUntilAsync(() => _launcher.Started.Count == 2);
        var secondStart = await Bridge.NextAsync("start");

        Assert.False(secondStart.TryGetProperty("storage", out _));
        Assert.NotEqual(initialState.UniqueId, secondStart.GetProperty("uniqueId").GetString());
        Assert.NotEqual(initialState.SerialNumber, secondStart.GetProperty("serialNumber").GetString());
        Assert.Null(_store.Load()!.Storage);
        Assert.Empty(_engine.Status.Apps);

        await _engine.StopAsync(CancellationToken.None);
        Assert.False(await _engine.ResetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Changing_ip_addresses_on_the_same_interface_restarts_the_bridge()
    {
        _network = new("Wi-Fi", "A wireless adapter", IsWired: false, HasIPv6: true, Addresses: "192.168.1.10,fe80::1");
        await StartReadyAsync();
        var first = Bridge;

        // Same interface and addresses: no restart.
        await _engine!.CheckNetworkAsync();
        Assert.Single(_launcher.Started);

        // Same interface name, new IP addresses: must restart.
        _network = _network with { Addresses = "10.0.0.25,fe80::2" };
        await _engine.CheckNetworkAsync();

        await WaitUntilAsync(() => _launcher.Started.Count == 2);
        Assert.True(first.IsDisposed);
        var restarted = await Bridge.NextAsync("start");
        Assert.Equal("Wi-Fi", restarted.GetProperty("networkInterface").GetString());
    }

    [Fact]
    public async Task Stopping_ends_the_bridge()
    {
        await StartReadyAsync();

        await _engine!.StopAsync(CancellationToken.None);

        Assert.True(Bridge.IsDisposed);
        Assert.Equal(EngineConnectionState.Disconnected, _engine.State);
        Assert.False(await _engine.OpenPairingAsync(CancellationToken.None));
        Assert.Equal("said last", _store.Load()!.Storage);
    }

    private async Task StartAsync(IEntityFilter? filter = null, bool waitForBridge = true)
    {
        var before = _launcher.Started.Count;
        _engine = new MatterEngine(
            _bus, _registry, Options.Create(_options), _store, _launcher, NullLogger<MatterEngine>.Instance, filter, _ => _network);
        await _engine.StartAsync(CancellationToken.None);
        if (waitForBridge)
        {
            await WaitUntilAsync(() => _launcher.Started.Count > before);
        }
    }

    private async Task StartReadyAsync()
    {
        await StartAsync();
        await Bridge.NextAsync("start");
        Bridge.Say(new { type = "ready", qrCode = "MT:ABC", manualCode = "34970112332" });
        await WaitUntilAsync(() => _engine!.State == EngineConnectionState.Connected);
    }

    private ValueTask RegisterAsync(string id, EntityKind kind, string name, string? deviceClass = null, string? unit = null) =>
        _registry.RegisterAsync(new EntityDescriptor { Id = id, Name = name, Kind = kind, DeviceClass = deviceClass, UnitOfMeasurement = unit });

    private ValueTask RegisterNumberAsync(string id) =>
        _registry.RegisterAsync(new EntityDescriptor { Id = id, Name = id, Kind = EntityKind.Number, Min = 0, Max = 100, Step = 1 });

    private ValueTask ReportAsync(string id, string state) => _bus.PublishAsync(new TelemetryEvent { SensorId = id, State = state });

    private async Task<ActionCommand> NextCommandAsync()
    {
        using var timeout = new CancellationTokenSource(Timeout);
        await foreach (var command in _commands.ReadAllAsync(timeout.Token))
        {
            return command;
        }

        throw new InvalidOperationException("The bus ended.");
    }

    private async Task WaitForStateAsync(string id, Func<JsonElement, bool> matches)
    {
        while (true)
        {
            var message = await Bridge.NextAsync("state");
            if (message.GetProperty("id").GetString() == id && message.TryGetProperty("state", out var state) && matches(state))
            {
                return;
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class FakeLauncher : IMatterBridgeLauncher
    {
        private readonly ManualResetEventSlim _released = new(initialState: true);

        public ConcurrentQueue<FakeBridge> Started { get; } = new();

        public bool IsAvailable { get; set; } = true;

        public void Hold() => _released.Reset();

        public void Release() => _released.Set();

        public IMatterBridge Start()
        {
            _released.Wait(Timeout);
            var bridge = new FakeBridge();
            Started.Enqueue(bridge);
            return bridge;
        }
    }

    private sealed class FakeBridge : IMatterBridge
    {
        private readonly Channel<string> _toEngine = Channel.CreateUnbounded<string>();
        private readonly ConcurrentQueue<JsonElement> _fromEngine = new();

        public bool IsDisposed { get; private set; }

        public string Errors => string.Empty;

        public void Say(object message) => _toEngine.Writer.TryWrite(JsonSerializer.Serialize(message));

        public void Say(string line) => _toEngine.Writer.TryWrite(line);

        public void End() => _toEngine.Writer.TryComplete();

        public int Pending(string type) => _fromEngine.Count(message => message.GetProperty("type").GetString() == type);

        /// <summary>The next message of that type; those of other types before it are passed over.</summary>
        public async Task<JsonElement> NextAsync(string type)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            while (true)
            {
                while (_fromEngine.TryDequeue(out var message))
                {
                    if (message.GetProperty("type").GetString() == type)
                    {
                        return message;
                    }
                }

                await Task.Delay(10, timeout.Token);
            }
        }

        public Task WriteLineAsync(string line, CancellationToken cancellationToken)
        {
            _fromEngine.Enqueue(JsonDocument.Parse(line).RootElement.Clone());
            return Task.CompletedTask;
        }

        public async Task<string?> ReadLineAsync()
        {
            try
            {
                return await _toEngine.Reader.ReadAsync();
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        /// <summary>Says goodbye as the bridge does: what it wants remembered is the last it says.</summary>
        public void EndInput()
        {
            Say(new { type = "storage", data = "said last" });
            End();
        }

        public void Kill() => End();

        public void Dispose()
        {
            IsDisposed = true;
            End();
        }
    }
}
