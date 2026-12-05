using HADA.Core;
using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Ipc;
using HADA.Presentation;
using HADA.Presentation.Localization;
using HADA.Presentation.ViewModels;

namespace HADA.Tests.Presentation;

public sealed class MatterAppViewModelTests : IAsyncLifetime
{
    private readonly ServiceControlClient _client = new();
    private readonly RecordingDesktop _desktop = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _client.DisposeAsync();

    private static MatterAppViewModel Shown(int vendorId, string label = "")
    {
        var app = new MatterAppViewModel("1", _ => Task.CompletedTask, () => true);
        app.Update(new MatterAppStatus(1, vendorId, label));
        return app;
    }

    [Fact]
    public void A_tuya_app_is_named_and_told_not_to_work_with_a_bridge()
    {
        var app = Shown(0x125D);

        Assert.Equal("Smart Life (Tuya)", app.Name);
        Assert.True(app.HasWarning);
    }

    [Theory]
    [InlineData(0x6006, "", "Google Home")]
    [InlineData(0x1349, "Home", "Apple Home (Home)")]
    public void Apps_that_support_bridges_are_shown_without_a_warning(int vendorId, string label, string name)
    {
        var app = Shown(vendorId, label);

        Assert.Equal(name, app.Name);
        Assert.False(app.HasWarning);
        Assert.Empty(app.Warning);
    }

    [Fact]
    public void Device_name_validation_checks_utf8_bytes_not_characters()
    {
        var form = new MatterFormViewModel(() => { });

        form.DeviceName = new string('a', 32);
        Assert.Null(form.Validate());

        // 16 Polish 2-byte letters = 32 UTF-8 bytes: fits.
        form.DeviceName = new string('ż', 16);
        Assert.Null(form.Validate());

        // 17 Polish 2-byte letters = 34 UTF-8 bytes: rejected despite being <= 32 chars.
        form.DeviceName = new string('ż', 17);
        Assert.NotNull(form.Validate());
    }

    [Fact]
    public void Excluding_and_reincluding_entities_updates_sorted_list_and_marks_dirty()
    {
        var changes = 0;
        var form = new MatterFormViewModel(() => changes++);

        form.SetEntityExcluded("z_entity", excluded: true);
        form.SetEntityExcluded("a_entity", excluded: true);
        form.SetEntityExcluded("a_entity", excluded: true);

        Assert.Equal(2, changes);
        Assert.True(form.IsEntityExcluded("a_entity"));
        Assert.True(form.IsEntityExcluded("z_entity"));
        Assert.Equal(["a_entity", "z_entity"], form.Sharing.ExcludedEntities);

        form.SetEntityExcluded("a_entity", excluded: false);

        Assert.Equal(3, changes);
        Assert.False(form.IsEntityExcluded("a_entity"));
        Assert.Equal(["z_entity"], form.Sharing.ExcludedEntities);
    }

    [Fact]
    public void Toggling_a_reach_row_updates_sharing_exclusions_and_reach_state()
    {
        var settings = new SettingsViewModel(_client, _desktop, isElevated: true);
        var matter = new MatterViewModel(_client, settings, _desktop);
        var mute = new EntityDescriptor { Id = "mute", Name = "Mute", Kind = EntityKind.Switch };
        var brightness = new EntityDescriptor { Id = BuiltInEntityIds.ScreenBrightness, Name = "Brightness", Kind = EntityKind.Number };
        var battery = new EntityDescriptor { Id = "battery_level", Name = "Battery", Kind = EntityKind.Sensor, DeviceClass = "battery", UnitOfMeasurement = "%" };
        var cpu = new EntityDescriptor { Id = "cpu_usage", Name = "CPU", Kind = EntityKind.Sensor, UnitOfMeasurement = "%" };

        matter.Update(
            new MatterStatus(IsIncluded: true, EngineConnectionState.Connected, null, []),
            [
                new EntityStatus(mute, IsEnabled: true, "service", "off", null),
                new EntityStatus(brightness, IsEnabled: true, "service", "80", null),
                new EntityStatus(battery, IsEnabled: true, "service", "95", null),
                new EntityStatus(cpu, IsEnabled: true, "service", "12", null),
            ]);

        var muteRow = Assert.Single(matter.Reach, r => r.Id == "mute");
        var brightnessRow = Assert.Single(matter.Reach, r => r.Id == BuiltInEntityIds.ScreenBrightness);
        var batteryRow = Assert.Single(matter.Reach, r => r.Id == "battery_level");
        var cpuRow = Assert.Single(matter.Reach, r => r.Id == "cpu_usage");

        Assert.True(muteRow.CanToggle);
        Assert.True(muteRow.IsIncluded);
        Assert.True(brightnessRow.CanToggle);
        Assert.Equal(Loc.Get("Matter_Kind_Light"), brightnessRow.Kind);
        Assert.True(batteryRow.CanToggle);
        Assert.Equal(Loc.Get("Matter_Kind_Battery"), batteryRow.Kind);
        Assert.False(cpuRow.CanToggle);

        // Exclude mute individually: sharing excludes it, row reflects it, and Alexa's missing list does not blame Alexa for it.
        muteRow.IsIncluded = false;

        Assert.Equal(["mute"], settings.Matter.Sharing.ExcludedEntities);
        Assert.False(muteRow.IsShared);
        Assert.False(muteRow.IsIncluded);
        Assert.Equal(Loc.Get("Matter_NotShared"), muteRow.Kind);
        Assert.All(matter.Missing, note => Assert.DoesNotContain("Mute", note.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Copy_code_sets_copied_feedback_and_resets_after_delay()
    {
        var now = new DateTimeOffset(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);
        var settings = new SettingsViewModel(_client, _desktop, isElevated: true);
        var matter = new MatterViewModel(_client, settings, _desktop, () => now, TimeSpan.FromMilliseconds(30));

        matter.Update(
            new MatterStatus(
                IsIncluded: true,
                EngineConnectionState.Connected,
                null,
                [],
                PairingOpenUntil: now.AddMinutes(14).AddSeconds(20),
                QrCode: "MT:TEST",
                ManualCode: "34970112332"),
            []);

        Assert.False(matter.CodeCopied);
        Assert.Equal(Loc.Get("Matter_PairCopy"), matter.CopyCodeText);
        Assert.Contains("14", matter.PairingText, StringComparison.Ordinal);

        matter.CopyCodeCommand.Execute(null);

        Assert.Equal(["34970112332"], _desktop.Copied);
        Assert.True(matter.CodeCopied);
        Assert.Equal(Loc.Get("Matter_PairCopied"), matter.CopyCodeText);

        await Task.Delay(120);

        Assert.False(matter.CodeCopied);
        Assert.Equal(Loc.Get("Matter_PairCopy"), matter.CopyCodeText);
    }

    [Fact]
    public void Pairing_text_shows_less_than_a_minute_when_almost_expired()
    {
        var now = new DateTimeOffset(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);
        var settings = new SettingsViewModel(_client, _desktop, isElevated: true);
        var matter = new MatterViewModel(_client, settings, _desktop, () => now, TimeSpan.FromSeconds(2));
        var until = now.AddSeconds(45);

        matter.Update(
            new MatterStatus(IsIncluded: true, EngineConnectionState.Connected, null, [], PairingOpenUntil: until),
            []);

        Assert.Equal(
            Loc.Format("Matter_PairingLessThanMinute", until.ToLocalTime().ToString("t", Loc.Culture)),
            matter.PairingText);
    }

    [Fact]
    public void Reset_confirmation_requires_elevation_and_running_state()
    {
        var locked = new MatterViewModel(_client, new SettingsViewModel(_client, _desktop, isElevated: false), _desktop);
        locked.Update(new MatterStatus(IsIncluded: true, EngineConnectionState.Connected, null, []), []);
        Assert.False(locked.ResetCommand.CanExecute(null));

        var elevated = new MatterViewModel(_client, new SettingsViewModel(_client, _desktop, isElevated: true), _desktop);
        elevated.Update(new MatterStatus(IsIncluded: true, EngineConnectionState.Disconnected, null, []), []);
        Assert.False(elevated.ResetCommand.CanExecute(null));

        elevated.Update(new MatterStatus(IsIncluded: true, EngineConnectionState.Connected, null, []), []);
        Assert.True(elevated.ResetCommand.CanExecute(null));

        elevated.ResetCommand.Execute(null);
        Assert.True(elevated.IsConfirmingReset);

        elevated.CancelResetCommand.Execute(null);
        Assert.False(elevated.IsConfirmingReset);
    }

    [Fact]
    public void Unchanged_status_poll_does_not_raise_full_tree_property_changed()
    {
        var settings = new SettingsViewModel(_client, _desktop, isElevated: true);
        var matter = new MatterViewModel(_client, settings, _desktop);
        var status = new MatterStatus(IsIncluded: true, EngineConnectionState.Connected, null, []);
        EntityStatus[] entities = [new EntityStatus(new EntityDescriptor { Id = "mute", Name = "Mute", Kind = EntityKind.Switch }, IsEnabled: true, "service", "off", null)];

        matter.Update(status, entities);

        var notifications = new List<string?>();
        matter.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        // Same status and same entity metadata (different live state value): should not trigger full invalidation.
        matter.Update(
            new MatterStatus(IsIncluded: true, EngineConnectionState.Connected, null, []),
            [new EntityStatus(new EntityDescriptor { Id = "mute", Name = "Mute", Kind = EntityKind.Switch }, IsEnabled: true, "service", "on", DateTimeOffset.UtcNow)]);

        Assert.Empty(notifications);
    }

    private sealed class RecordingDesktop : IDesktop
    {
        public List<string> Copied { get; } = [];

        public bool StartsWithSystem { get; set; }

        public bool RunsAsSessionUser => true;

        public void CopyText(string text) => Copied.Add(text);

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
