using HADA.Core.Entities;

namespace HADA.Engine.Matter;

public sealed class MatterOptions
{
    public const string SectionName = "Matter";

    /// <summary>The port Matter devices use unless told otherwise. Alexa pairs reliably with no other.</summary>
    public const int DefaultPort = 5540;

    /// <summary>The longest name a Matter device can have, in UTF-8 bytes.</summary>
    public const int MaxNameLength = MatterDevices.MaxNameBytes;

    public bool Enabled { get; set; }

    /// <summary>What the computer is called in the apps; its own name when empty.</summary>
    public string? DeviceName { get; set; }

    public int Port { get; set; } = DefaultPort;

    /// <summary>The network interface to announce the computer on; chosen by HADA when empty.</summary>
    public string? NetworkInterface { get; set; }

    public bool ShareControls { get; set; } = true;

    public bool ShareSensors { get; set; } = true;

    public bool ShareButtons { get; set; } = true;

    public bool SharePowerButtons { get; set; }

    public bool ShareQuickActions { get; set; } = true;

    public MatterVolume Volume { get; set; }

    /// <summary>Entity ids kept out of Matter even while enabled for Home Assistant and allowed by their category.</summary>
    public List<string> ExcludedEntities { get; set; } = [];

    /// <summary>How long to wait before the bridge is started again after it ended, doubled each time up to five minutes.</summary>
    public TimeSpan RestartDelay { get; set; } = TimeSpan.FromSeconds(5);

    public MatterSharing ToSharing() => new()
    {
        Controls = ShareControls,
        Sensors = ShareSensors,
        Buttons = ShareButtons,
        PowerButtons = SharePowerButtons,
        QuickActions = ShareQuickActions,
        Volume = Volume,
        ExcludedEntities = [.. ExcludedEntities.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
    };
}
