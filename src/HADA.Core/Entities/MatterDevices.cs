using System.Text;

namespace HADA.Core.Entities;

/// <summary>What an entity is in Matter. The names are those the bridge knows them by, in lowercase.</summary>
public enum MatterKind
{
    /// <summary>Matter has no kind of device it could be.</summary>
    None,

    /// <summary>A plug that can be switched on and off.</summary>
    Outlet,

    /// <summary>A plug that goes off again by itself: switching it on is the press.</summary>
    Button,

    /// <summary>A dimmable light, such as screen brightness.</summary>
    Light,

    /// <summary>A plug that can be dimmed.</summary>
    Dimmer,

    Speaker,

    /// <summary>A contact sensor: open while the entity is on.</summary>
    Contact,

    Occupancy,

    Temperature,

    Humidity,

    Illuminance,

    Pressure,

    /// <summary>A rechargeable battery power source (charge level and charging state).</summary>
    Battery,

    /// <summary>A button of the computer's own, which automations can start from.</summary>
    Press,
}

/// <summary>The apps, and the hubs behind them, that a computer can be added to through Matter.</summary>
public enum MatterApp
{
    GoogleHome,
    AmazonAlexa,
    AppleHome,
    SmartThings,
    HomeAssistant,
}

/// <summary>Whether an app shows a kind of device.</summary>
public enum MatterReach
{
    No,

    /// <summary>The app's maker does not say; it has to be tried.</summary>
    Unconfirmed,

    Yes,
}

/// <summary>What the volume is shared as: not every app shows a speaker.</summary>
public enum MatterVolume
{
    Speaker,
    Dimmer,
}

/// <summary>What of this computer is shared through Matter.</summary>
public sealed record MatterSharing
{
    private readonly IReadOnlyList<string> _excludedEntities = [];

    /// <summary>Switches, volume and brightness.</summary>
    public bool Controls { get; init; } = true;

    public bool Sensors { get; init; } = true;

    public bool Buttons { get; init; } = true;

    /// <summary>
    /// The buttons that end what the user is doing: sleep, hibernate, shut down, restart, sign out. Off unless the
    /// user chose it, also when they are on elsewhere: everyone in the home can press what is in an app such as
    /// Google Home, by voice too.
    /// </summary>
    public bool PowerButtons { get; init; }

    public bool QuickActions { get; init; } = true;

    public MatterVolume Volume { get; init; }

    /// <summary>Entity ids kept out of Matter even while enabled for Home Assistant and allowed by their category.</summary>
    public IReadOnlyList<string> ExcludedEntities
    {
        get => _excludedEntities;
        init => _excludedEntities = value ?? [];
    }

    public bool IsExcluded(string entityId) => ExcludedEntities.Contains(entityId, StringComparer.Ordinal);

    public bool Equals(MatterSharing? other) =>
        other is not null
        && Controls == other.Controls
        && Sensors == other.Sensors
        && Buttons == other.Buttons
        && PowerButtons == other.PowerButtons
        && QuickActions == other.QuickActions
        && Volume == other.Volume
        && ExcludedEntities.Order(StringComparer.Ordinal).SequenceEqual(other.ExcludedEntities.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Controls);
        hash.Add(Sensors);
        hash.Add(Buttons);
        hash.Add(PowerButtons);
        hash.Add(QuickActions);
        hash.Add(Volume);
        foreach (var id in ExcludedEntities.Order(StringComparer.Ordinal))
        {
            hash.Add(id, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// How HADA's entities are told in Matter, which knows kinds of devices found in a home and not what a computer
/// has, and which apps show them. Used by the engine, and by the window to say what will be missing where.
/// </summary>
public static class MatterDevices
{
    /// <summary>
    /// The longest device name Matter allows for <c>NodeLabel</c> and <c>ProductName</c>, in UTF-8 bytes
    /// (not UTF-16 characters: non-ASCII letters such as Polish diacritics take two bytes each).
    /// </summary>
    public const int MaxNameBytes = 32;

    private static readonly string[] OccupancyClasses = ["occupancy", "presence", "motion", "moving"];

    private static readonly string[] PowerButtonIds =
    [
        BuiltInEntityIds.Sleep,
        BuiltInEntityIds.Hibernate,
        BuiltInEntityIds.Shutdown,
        BuiltInEntityIds.Restart,
        BuiltInEntityIds.SignOut,
    ];

    /// <summary>The apps, in the order they are listed in.</summary>
    public static IReadOnlyList<MatterApp> Apps { get; } = Enum.GetValues<MatterApp>();

    /// <summary>Whether <paramref name="name"/> fits within Matter's 32-byte UTF-8 label limit.</summary>
    public static bool FitsName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Encoding.UTF8.GetByteCount(name) <= MaxNameBytes;
    }

    /// <summary>Cuts a name to at most <paramref name="maxBytes"/> UTF-8 bytes without splitting a Unicode scalar value.</summary>
    public static string ShortenName(string name, int maxBytes = MaxNameBytes)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (maxBytes <= 0)
        {
            return string.Empty;
        }

        if (Encoding.UTF8.GetByteCount(name) <= maxBytes)
        {
            return name;
        }

        var bytes = 0;
        var chars = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            var next = bytes + rune.Utf8SequenceLength;
            if (next > maxBytes)
            {
                break;
            }

            bytes = next;
            chars += rune.Utf16SequenceLength;
        }

        return name[..chars].TrimEnd();
    }

    /// <summary>What the entity is in Matter, whether or not it is shared.</summary>
    public static MatterKind KindOf(EntityDescriptor entity, MatterVolume volume = MatterVolume.Speaker)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return entity.Kind switch
        {
            EntityKind.Switch => MatterKind.Outlet,
            EntityKind.Button => MatterKind.Button,
            EntityKind.Number when entity.Id == BuiltInEntityIds.VolumeLevel && volume == MatterVolume.Speaker => MatterKind.Speaker,
            EntityKind.Number when entity.Id == BuiltInEntityIds.ScreenBrightness => MatterKind.Light,
            EntityKind.Number => MatterKind.Dimmer,
            EntityKind.Trigger => MatterKind.Press,
            EntityKind.BinarySensor =>
                entity.Id == BuiltInEntityIds.UserActive || OccupancyClasses.Contains(entity.DeviceClass, StringComparer.Ordinal)
                    ? MatterKind.Occupancy
                    : MatterKind.Contact,
            EntityKind.Sensor => SensorKindOf(entity),
            _ => MatterKind.None,
        };
    }

    /// <summary>Whether the entity's category switch takes it in, ignoring per-entity exclusions.</summary>
    public static bool IsSharedByCategory(EntityDescriptor entity, MatterSharing sharing)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(sharing);
        return KindOf(entity, sharing.Volume) != MatterKind.None
            && entity.Kind switch
            {
                EntityKind.Switch or EntityKind.Number => sharing.Controls,
                EntityKind.Button => IsPowerButton(entity.Id) ? sharing.PowerButtons : sharing.Buttons,
                EntityKind.Trigger => sharing.QuickActions,
                _ => sharing.Sensors,
            };
    }

    /// <summary>Whether the user's choice of what to share takes the entity in. What Matter has no kind for never is.</summary>
    public static bool IsShared(EntityDescriptor entity, MatterSharing sharing) =>
        IsSharedByCategory(entity, sharing) && !sharing.IsExcluded(entity.Id);

    public static bool IsPowerButton(string entityId) => PowerButtonIds.Contains(entityId, StringComparer.Ordinal);

    /// <summary>
    /// Whether an app shows devices of a kind, as its maker lists them (looked up in December 2026): Google's
    /// "Supported devices", Amazon's "Supported Matter device categories", SmartThings' list for partners, Apple's
    /// list of kinds of accessories, and Home Assistant's own code.
    /// </summary>
    public static MatterReach ReachOf(MatterKind kind, MatterApp app) => (kind, app) switch
    {
        (MatterKind.None, _) => MatterReach.No,

        // A plug or dimmable light is supported everywhere.
        (MatterKind.Outlet or MatterKind.Button or MatterKind.Light, _) => MatterReach.Yes,
        (MatterKind.Contact or MatterKind.Occupancy or MatterKind.Temperature or MatterKind.Humidity, _) => MatterReach.Yes,

        (MatterKind.Dimmer, MatterApp.AppleHome) => MatterReach.Unconfirmed,
        (MatterKind.Dimmer, _) => MatterReach.Yes,

        (MatterKind.Speaker, MatterApp.AmazonAlexa) => MatterReach.No,
        (MatterKind.Speaker, MatterApp.AppleHome) => MatterReach.Unconfirmed,
        (MatterKind.Speaker, _) => MatterReach.Yes,

        // Alexa knows light sensors as part of night lights, and nothing to show them with.
        (MatterKind.Illuminance, MatterApp.AmazonAlexa) => MatterReach.Unconfirmed,
        (MatterKind.Illuminance, _) => MatterReach.Yes,

        (MatterKind.Pressure, MatterApp.AmazonAlexa) => MatterReach.No,
        (MatterKind.Pressure, MatterApp.AppleHome) => MatterReach.Unconfirmed,
        (MatterKind.Pressure, _) => MatterReach.Yes,

        (MatterKind.Battery, MatterApp.HomeAssistant) => MatterReach.Yes,
        (MatterKind.Battery, MatterApp.AmazonAlexa) => MatterReach.No,
        (MatterKind.Battery, _) => MatterReach.Unconfirmed,

        (MatterKind.Press, MatterApp.GoogleHome) => MatterReach.No,
        (MatterKind.Press, MatterApp.AppleHome) => MatterReach.Unconfirmed,
        (MatterKind.Press, _) => MatterReach.Yes,

        _ => MatterReach.No,
    };

    private static MatterKind SensorKindOf(EntityDescriptor entity) => (entity.DeviceClass, entity.UnitOfMeasurement) switch
    {
        ("temperature", "°C" or "°F" or "K") => MatterKind.Temperature,
        ("humidity", "%") => MatterKind.Humidity,
        ("illuminance", "lx") => MatterKind.Illuminance,
        ("pressure" or "atmospheric_pressure", "hPa" or "mbar" or "kPa" or "Pa") => MatterKind.Pressure,
        ("battery", "%") => MatterKind.Battery,

        // A custom sensor has a unit and no device class; a temperature's unit says enough.
        (null, "°C" or "°F") => MatterKind.Temperature,
        (null, "lx") => MatterKind.Illuminance,
        _ => MatterKind.None,
    };
}
