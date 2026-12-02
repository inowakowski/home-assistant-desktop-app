using System.Runtime.Versioning;
using System.Security.Principal;
using HADA.Core;
using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Core.Messaging;
using HADA.Ipc;
using HADA.Presentation;
using HADA.Presentation.Localization;
using HADA.Presentation.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HADA.Tests.Ipc;

/// <summary>The settings window's control API over a real pipe, backed by a fake <see cref="IServiceControl"/>.</summary>
public sealed class IpcControlTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // The server keeps to the installed service's rules on every system, so saving needs an elevated administrator.
    private readonly IpcOptions _options = new()
    {
        PipeName = "HADA.T." + Guid.NewGuid().ToString("N")[..12],
        ClientName = "test-tray",
        MinReconnectDelay = TimeSpan.FromMilliseconds(50),
        TrustSameUser = false,
    };

    private readonly ChannelEventBus _serviceBus = new();
    private readonly EntityRegistry _serviceRegistry;
    private readonly FakeServiceControl _control;
    private readonly IpcServer _server;
    private readonly ServiceControlClient _client;

    public IpcControlTests()
    {
        _serviceRegistry = new EntityRegistry(_serviceBus);
        _control = new FakeServiceControl(_serviceRegistry);
        _server = new IpcServer(_serviceBus, _serviceRegistry, Options.Create(_options), NullLogger<IpcServer>.Instance, _control);
        _client = new ServiceControlClient(ClientOptions("test-window"));
    }

    /// <summary>
    /// The clients take the pipe of the user running the tests for the service's, as a portable copy's clients do;
    /// the installed app's clients would refuse it, since their service is SYSTEM.
    /// </summary>
    private IpcOptions ClientOptions(string clientName) => new()
    {
        PipeName = _options.PipeName,
        ClientName = clientName,
        MinReconnectDelay = _options.MinReconnectDelay,
        TrustSameUser = true,
    };

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.StopAsync(CancellationToken.None);
        _server.Dispose();
        await _serviceBus.DisposeAsync();
    }

    [Fact]
    public async Task Status_lists_connected_trays_and_the_entities_they_own()
    {
        await _server.StartAsync(CancellationToken.None);
        await using var trayBus = new ChannelEventBus();
        var trayRegistry = new EntityRegistry(trayBus);
        using var tray = new IpcClient(trayBus, trayRegistry, Options.Create(ClientOptions("test-tray")), NullLogger<IpcClient>.Instance);
        await tray.StartAsync(CancellationToken.None);
        await trayRegistry.RegisterAsync(new EntityDescriptor { Id = "audio_volume", Name = "Volume", Kind = EntityKind.Sensor });
        await WaitUntilAsync(() => _serviceRegistry.TryGet("audio_volume", out _));

        var status = await _client.GetStatusAsync();

        Assert.Equal(["test-tray"], status.SensorClients);
        Assert.Equal("test-tray", Assert.Single(status.Entities).Source);
        await tray.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Settings_and_logs_are_readable_without_elevation()
    {
        await _server.StartAsync(CancellationToken.None);

        var settings = await _client.GetSettingsAsync();
        var logs = await _client.GetLogsAsync(afterSequence: 0);

        Assert.Equal("broker.local", Assert.Single(settings.MqttServers).Settings.Host);
        Assert.Equal(FakeServiceControl.CustomSensor, Assert.Single(settings.CustomSensors));
        Assert.Equal("hello", Assert.Single(logs).Message);
        Assert.True(settings.Updates.IncludePrereleases);
    }

    [Fact]
    public async Task Looking_for_an_update_needs_no_elevation()
    {
        await _server.StartAsync(CancellationToken.None);

        var result = await _client.CheckForUpdateAsync();

        Assert.Equal(UpdateCheckOutcome.UpdateAvailable, result.Outcome);
        Assert.Equal("9.9.9", result.LatestVersion);
    }

    [Fact]
    public async Task Changing_how_updates_are_looked_for_needs_no_elevation()
    {
        await _server.StartAsync(CancellationToken.None);

        var result = await _client.SaveUpdateSettingsAsync(new UpdateSettings(CheckAutomatically: false, IncludePrereleases: true));

        Assert.True(result.Success);
        Assert.Equal(new UpdateSettings(CheckAutomatically: false, IncludePrereleases: true), _control.SavedUpdates);
    }

    [Fact]
    public async Task The_window_saves_an_update_switch_at_once_without_being_unlocked()
    {
        await _server.StartAsync(CancellationToken.None);
        var settings = new SettingsViewModel(_client, new NoDesktop(), isElevated: false);
        await settings.LoadAsync();

        settings.CheckUpdatesAutomatically = false;
        await WaitUntilAsync(() => _control.SavedUpdates is not null);

        Assert.False(settings.CanEdit);
        Assert.True(settings.CanChangeUpdates);
        Assert.False(settings.IsDirty);
        Assert.Equal(new UpdateSettings(CheckAutomatically: false, IncludePrereleases: true), _control.SavedUpdates);
        Assert.Equal(0, _control.SaveCalls);
    }

    [Fact]
    public async Task Saving_settings_requires_an_elevated_administrator()
    {
        await _server.StartAsync(CancellationToken.None);
        var update = new SettingsUpdate(
            [new MqttServerUpdate(FakeServiceControl.Mqtt, SecretUpdate.Unchanged)], [new HomeAssistantServerUpdate(FakeServiceControl.HomeAssistant, SecretUpdate.Unchanged)], [], [], []);

        if (IsElevatedAdministrator())
        {
            Assert.True((await _client.SaveSettingsAsync(update)).Success);
            Assert.Equal(1, _control.SaveCalls);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ServiceControlException>(() => _client.SaveSettingsAsync(update));
            Assert.Equal(IpcError.Unauthorized, error.Error);
            await Assert.ThrowsAsync<ServiceControlException>(() => _client.TestConnectionAsync(ConnectionTarget.Mqtt, update));
            Assert.Equal(0, _control.SaveCalls);
            Assert.Equal(0, _control.TestCalls);
        }
    }

    [Fact]
    public async Task A_portable_copys_service_lets_its_own_user_save_settings_without_elevation()
    {
        // The service of a portable copy runs as the user; what its settings can make it do, that user can do anyway.
        var options = new IpcOptions { PipeName = "HADA.T." + Guid.NewGuid().ToString("N")[..12], ClientName = "ui", TrustSameUser = true };
        using var server = new IpcServer(_serviceBus, _serviceRegistry, Options.Create(options), NullLogger<IpcServer>.Instance, _control);
        await server.StartAsync(CancellationToken.None);
        await using var client = new ServiceControlClient(options);
        var before = _control.SaveCalls;

        var update = new SettingsUpdate(
            [new MqttServerUpdate(FakeServiceControl.Mqtt, SecretUpdate.Unchanged)], [new HomeAssistantServerUpdate(FakeServiceControl.HomeAssistant, SecretUpdate.Unchanged)], [], [], []);
        Assert.True((await client.SaveSettingsAsync(update)).Success);
        Assert.True((await client.TestConnectionAsync(ConnectionTarget.Mqtt, update)).Success);

        Assert.Equal(before + 1, _control.SaveCalls);
        await server.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Deciding_who_controls_the_computer_through_matter_requires_an_elevated_administrator()
    {
        await _server.StartAsync(CancellationToken.None);

        foreach (var action in Enum.GetValues<MatterAction>())
        {
            if (IsElevatedAdministrator())
            {
                Assert.True((await _client.RunMatterActionAsync(action, 1)).Success);
            }
            else
            {
                var error = await Assert.ThrowsAsync<ServiceControlException>(() => _client.RunMatterActionAsync(action, 1));
                Assert.Equal(IpcError.Unauthorized, error.Error);
                Assert.Empty(_control.MatterActions);
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Matters_codes_are_told_to_administrators_while_the_computer_can_be_added_and_to_nobody_else(bool pairing)
    {
        await _server.StartAsync(CancellationToken.None);
        _control.Matter = new MatterStatus(
            true, EngineConnectionState.Connected, null, [new MatterAppStatus(1, 0x6006, "Home")],
            pairing ? DateTimeOffset.UtcNow.AddMinutes(15) : null, "MT:ABC", "34970112332", "Wi-Fi");

        var status = await _client.GetMatterStatusAsync();

        Assert.Equal(new MatterAppStatus(1, 0x6006, "Home"), Assert.Single(status.Apps));
        Assert.Equal(pairing, status.PairingOpenUntil is not null);
        Assert.Equal(pairing && IsElevatedAdministrator() ? ("MT:ABC", "34970112332") : (null, null), (status.QrCode, status.ManualCode));
    }

    [Fact]
    public async Task Matters_page_shows_the_codes_and_says_what_each_app_will_not_show()
    {
        var options = new IpcOptions { PipeName = "HADA.T." + Guid.NewGuid().ToString("N")[..12], ClientName = "ui", TrustSameUser = true };
        using var server = new IpcServer(_serviceBus, _serviceRegistry, Options.Create(options), NullLogger<IpcServer>.Instance, _control);
        await server.StartAsync(CancellationToken.None);
        await using var client = new ServiceControlClient(options);
        _control.Settings = _control.Settings with { Matter = new MatterSettings(Enabled: true) };
        _control.Matter = new MatterStatus(
            true, EngineConnectionState.Connected, null, [new MatterAppStatus(1, 0x1217, "")], DateTimeOffset.UtcNow.AddMinutes(15), "MT:ABC", "34970112332",
            Numbers: new Dictionary<string, int> { ["audio_mute"] = 7, ["cpu_load"] = 3 });
        await _serviceRegistry.RegisterAsync(new EntityDescriptor { Id = "cpu_load", Name = "CPU load", Kind = EntityKind.Sensor, UnitOfMeasurement = "%" });
        await _serviceRegistry.RegisterAsync(new EntityDescriptor { Id = "audio_mute", Name = "Mute", Kind = EntityKind.Switch });
        await _serviceRegistry.RegisterAsync(new EntityDescriptor { Id = "volume_level", Name = "Volume level", Kind = EntityKind.Number });
        var settings = new SettingsViewModel(client, new NoDesktop(), isElevated: true);
        await settings.LoadAsync();
        var matter = new MatterViewModel(client, settings, new NoDesktop());

        matter.Update(await client.GetMatterStatusAsync(), (await client.GetStatusAsync()).Entities);

        Assert.True(matter.IsOn);
        Assert.True(matter.ShowsCodes);
        Assert.Equal("3497-011-2332", matter.ManualCode);
        Assert.Equal("Amazon Alexa", Assert.Single(matter.Apps).Name);
        Assert.Equal(3, matter.Reach.Count);
        Assert.All(matter.Reach, row => Assert.Equal(MatterDevices.Apps.Count, row.Marks.Count));
        var alexa = Assert.Single(matter.Missing, line => line.Connection == "Alexa").Text;
        Assert.Contains("CPU load", alexa, StringComparison.Ordinal);
        Assert.Contains("Volume level", alexa, StringComparison.Ordinal);
        Assert.DoesNotContain("Mute", alexa, StringComparison.Ordinal);

        // Where an app shows its own names, the number tells which device is which; nothing that is not shared has one.
        Assert.Equal(Loc.Format("Matter_KindNumber", Loc.Get("Matter_Kind_Outlet"), 7), Assert.Single(matter.Reach, row => row.Id == "audio_mute").Kind);
        Assert.Equal(Loc.Get("Matter_Kind_None"), Assert.Single(matter.Reach, row => row.Id == "cpu_load").Kind);

        // Before it is saved, so that the choice can be made by what it does.
        settings.Matter.VolumeAsDimmer = true;
        Assert.True(settings.IsDirty);
        Assert.DoesNotContain("Volume level", Assert.Single(matter.Missing, line => line.Connection == "Alexa").Text, StringComparison.Ordinal);

        await server.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Client_reports_when_the_service_is_not_running()
    {
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => _client.GetStatusAsync());
    }

    // Only Windows has administrators who can save an installed service's settings.
    private static bool IsElevatedAdministrator() => OperatingSystem.IsWindows() && IsWindowsAdministrator();

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (!condition())
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private sealed class FakeServiceControl(IEntityRegistry registry) : IServiceControl
    {
        public static readonly MqttSettings Mqtt = new("broker.local", 1883, false, "", "", "", "homeassistant", "hada") { Id = "default" };
        public static readonly HomeAssistantSettings HomeAssistant = new("", "", "", "hada_command") { Id = "default" };
        public static readonly CustomSensorDefinition CustomSensor = new()
        {
            Id = "game_running",
            Name = "Game running",
            Type = CustomSensorType.ProcessRunning,
            Value = "game",
            IntervalSeconds = 5,
        };

        public int SaveCalls { get; private set; }

        public UpdateSettings? SavedUpdates { get; private set; }

        public int TestCalls { get; private set; }

        public MatterStatus Matter { get; set; } = new(true, EngineConnectionState.Connected, null, []);

        public List<(MatterAction Action, int? App)> MatterActions { get; } = [];

        public Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ServiceStatus(
                "1.0.0",
                DateTimeOffset.Now,
                [],
                [],
                [.. registry.Entities.Select(entity => new EntityStatus(entity, true, "service", null, null))]));

        public SettingsSnapshot Settings { get; set; } = new(
            [new MqttServerSnapshot(Mqtt, false)], [new HomeAssistantServerSnapshot(HomeAssistant, false)], [], [CustomSensor], [], new UpdateSettings(IncludePrereleases: true), new MatterSettings());

        public Task<SettingsSnapshot> GetSettingsAsync(CancellationToken cancellationToken) => Task.FromResult(Settings);

        public Task<OperationResult> SaveSettingsAsync(SettingsUpdate settings, CancellationToken cancellationToken)
        {
            SaveCalls++;
            return Task.FromResult(new OperationResult(true));
        }

        public Task<OperationResult> SaveUpdateSettingsAsync(UpdateSettings updates, CancellationToken cancellationToken)
        {
            SavedUpdates = updates;
            return Task.FromResult(new OperationResult(true));
        }

        public Task<OperationResult> TestConnectionAsync(
            ConnectionTarget target, SettingsUpdate settings, string? serverId, CancellationToken cancellationToken)
        {
            TestCalls++;
            return Task.FromResult(new OperationResult(true));
        }

        public IReadOnlyList<LogEntry> GetLogs(long afterSequence, int maxCount) =>
            [new LogEntry(1, DateTimeOffset.Now, LogLevel.Information, "Test", "hello", null)];

        public Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new UpdateCheckResult(UpdateCheckOutcome.UpdateAvailable, DateTimeOffset.Now, "9.9.9", "https://example.com/v9.9.9"));

        public Task<MatterStatus> GetMatterStatusAsync(CancellationToken cancellationToken) => Task.FromResult(Matter);

        public Task<OperationResult> RunMatterActionAsync(MatterAction action, int? app, CancellationToken cancellationToken)
        {
            MatterActions.Add((action, app));
            return Task.FromResult(new OperationResult(true));
        }
    }

    private sealed class NoDesktop : IDesktop
    {
        public bool StartsWithSystem { get; set; }

        public bool RunsAsSessionUser => true;

        public void CopyText(string text)
        {
        }

        public void OpenInBrowser(Uri address)
        {
        }

        public void StartInstaller(string path)
        {
        }

        public IReadOnlyList<InstalledBrowser> InstalledBrowsers() => [];

        public IReadOnlyList<UsbDeviceOption> ConnectedUsbDevices() => [];

        public IReadOnlyList<string> ConnectedNetworks() => [];
    }
}
