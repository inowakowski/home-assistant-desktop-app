using HADA.Core.Entities;
using HADA.Engine.Matter;

namespace HADA.Tests.Matter;

public sealed class MatterDevicesTests
{
    private static EntityDescriptor Entity(string id, EntityKind kind, string? deviceClass = null, string? unit = null) =>
        new() { Id = id, Name = id, Kind = kind, DeviceClass = deviceClass, UnitOfMeasurement = unit };

    [Theory]
    [InlineData("audio_mute", EntityKind.Switch, null, null, MatterKind.Outlet)]
    [InlineData("lock_screen", EntityKind.Button, null, null, MatterKind.Button)]
    [InlineData("volume_level", EntityKind.Number, null, "%", MatterKind.Speaker)]
    [InlineData("screen_brightness", EntityKind.Number, null, "%", MatterKind.Dimmer)]
    [InlineData("user_active", EntityKind.BinarySensor, null, null, MatterKind.Occupancy)]
    [InlineData("someone_here", EntityKind.BinarySensor, "presence", null, MatterKind.Occupancy)]
    [InlineData("lid_open", EntityKind.BinarySensor, "opening", null, MatterKind.Contact)]
    [InlineData("camera_in_use", EntityKind.BinarySensor, null, null, MatterKind.Contact)]
    [InlineData("quick", EntityKind.Trigger, null, null, MatterKind.Press)]
    [InlineData("room", EntityKind.Sensor, "temperature", "°C", MatterKind.Temperature)]
    [InlineData("custom_room", EntityKind.Sensor, null, "°C", MatterKind.Temperature)]
    [InlineData("damp", EntityKind.Sensor, "humidity", "%", MatterKind.Humidity)]
    [InlineData("light", EntityKind.Sensor, null, "lx", MatterKind.Illuminance)]
    [InlineData("air", EntityKind.Sensor, "atmospheric_pressure", "hPa", MatterKind.Pressure)]

    // A percentage is not a humidity.
    [InlineData("cpu_load", EntityKind.Sensor, null, "%", MatterKind.None)]
    [InlineData("battery_level", EntityKind.Sensor, "battery", "%", MatterKind.None)]
    [InlineData("active_window", EntityKind.Sensor, null, null, MatterKind.None)]
    [InlineData("air_psi", EntityKind.Sensor, "pressure", "psi", MatterKind.None)]
    [InlineData("media_player", EntityKind.MediaPlayer, null, null, MatterKind.None)]
    [InlineData("notification", EntityKind.Notify, null, null, MatterKind.None)]
    public void Every_entity_is_the_kind_of_device_closest_to_it(string id, EntityKind kind, string? deviceClass, string? unit, MatterKind expected) =>
        Assert.Equal(expected, MatterDevices.KindOf(Entity(id, kind, deviceClass, unit)));

    [Fact]
    public void The_volume_can_be_a_dimmer_for_apps_that_show_no_speaker()
    {
        var volume = Entity("volume_level", EntityKind.Number);

        Assert.Equal(MatterReach.No, MatterDevices.ReachOf(MatterDevices.KindOf(volume), MatterApp.AmazonAlexa));
        Assert.Equal(MatterKind.Dimmer, MatterDevices.KindOf(volume, MatterVolume.Dimmer));
        Assert.Equal(MatterReach.Yes, MatterDevices.ReachOf(MatterKind.Dimmer, MatterApp.AmazonAlexa));
    }

    [Theory]
    [InlineData("sleep")]
    [InlineData("hibernate")]
    [InlineData("shutdown")]
    [InlineData("restart")]
    [InlineData("sign_out")]
    public void What_ends_the_users_work_is_shared_only_when_asked_for(string id)
    {
        var button = Entity(id, EntityKind.Button);

        Assert.False(MatterDevices.IsShared(button, new MatterSharing()));
        Assert.True(MatterDevices.IsShared(button, new MatterSharing { PowerButtons = true }));
        Assert.True(MatterDevices.IsShared(button, new MatterSharing { PowerButtons = true, Buttons = false }));
    }

    [Fact]
    public void Each_kind_of_entity_is_shared_by_its_own_switch()
    {
        var all = new MatterSharing();

        Assert.True(MatterDevices.IsShared(Entity("audio_mute", EntityKind.Switch), all));
        Assert.False(MatterDevices.IsShared(Entity("audio_mute", EntityKind.Switch), all with { Controls = false }));
        Assert.False(MatterDevices.IsShared(Entity("lid_open", EntityKind.BinarySensor), all with { Sensors = false }));
        Assert.False(MatterDevices.IsShared(Entity("lock_screen", EntityKind.Button), all with { Buttons = false }));
        Assert.False(MatterDevices.IsShared(Entity("quick", EntityKind.Trigger), all with { QuickActions = false }));
        Assert.False(MatterDevices.IsShared(Entity("cpu_load", EntityKind.Sensor, unit: "%"), all));
    }

    [Fact]
    public void What_matter_has_no_kind_for_is_shown_by_no_app() =>
        Assert.All(MatterDevices.Apps, app => Assert.Equal(MatterReach.No, MatterDevices.ReachOf(MatterKind.None, app)));

    [Fact]
    public void Every_kind_is_shown_by_some_app() =>
        Assert.All(
            Enum.GetValues<MatterKind>().Where(kind => kind != MatterKind.None),
            kind => Assert.Contains(MatterDevices.Apps, app => MatterDevices.ReachOf(kind, app) == MatterReach.Yes));

    [Theory]
    [InlineData("desk", "Mute", "desk Mute")]
    [InlineData("a-computer-with-a-long-name", "Silence notifications", "a-computer Silence notifications")]
    [InlineData("desk", "An entity whose name fills all of it", "An entity whose name fills all o")]
    public void Names_fit_into_what_matter_allows_and_keep_what_tells_them_apart(string computer, string entity, string expected)
    {
        var name = MatterEngine.NameOf(computer, entity);

        Assert.Equal(expected, name);
        Assert.True(name.Length <= MatterOptions.MaxNameLength);
    }

    [Fact]
    public void Passcodes_are_none_of_those_ruled_out()
    {
        Assert.All(Enumerable.Range(0, 1000), _ => Assert.True(MatterState.IsAllowed(MatterState.NewPasscode())));
        Assert.All(
            (int[])[0, 11111111, 22222222, 99999999, 12345678, 87654321, -1, 100000000],
            passcode => Assert.False(MatterState.IsAllowed(passcode)));
    }

    [Fact]
    public void What_is_secret_is_not_in_the_text_of_the_state()
    {
        var state = MatterState.Create() with { Storage = "keys" };

        Assert.DoesNotContain(state.Passcode.ToString(System.Globalization.CultureInfo.InvariantCulture), state.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("keys", state.ToString(), StringComparison.Ordinal);
    }
}
