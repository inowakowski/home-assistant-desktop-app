using System.Runtime.CompilerServices;
using HADA.Core;
using HADA.Core.Entities;
using HADA.Ipc;
using HADA.Presentation.Localization;
using HADA.Presentation.Mvvm;

namespace HADA.Presentation.ViewModels;

/// <summary>A network interface to choose, or, with no name, leaving the choice to HADA.</summary>
public sealed record MatterNetworkOption(string Name, string Text);

/// <summary>The Matter settings as they are being edited. Part of the settings that are saved together.</summary>
public sealed class MatterFormViewModel : ObservableObject
{
    private readonly Action _changed;
    private MatterSettings _settings = new();
    private IReadOnlyList<MatterNetworkOption> _networks;

    /// <param name="changed">Called after every edit.</param>
    public MatterFormViewModel(Action changed)
    {
        _changed = changed;
        _networks = NetworksWith(string.Empty);
    }

    public string MachineNamePlaceholder { get; } = Environment.MachineName;

    public bool Enabled { get => _settings.Enabled; set => Edit(_settings with { Enabled = value }); }

    public string DeviceName { get => _settings.DeviceName; set => Edit(_settings with { DeviceName = value ?? string.Empty }); }

    /// <summary><see langword="null"/> while the field is empty, which stands for the usual one.</summary>
    public decimal? Port { get => _settings.Port; set => Edit(_settings with { Port = (int)(value ?? MatterSettings.DefaultPort) }); }

    public bool ShareControls { get => Sharing.Controls; set => Edit(Sharing with { Controls = value }); }

    public bool ShareSensors { get => Sharing.Sensors; set => Edit(Sharing with { Sensors = value }); }

    public bool ShareButtons { get => Sharing.Buttons; set => Edit(Sharing with { Buttons = value }); }

    public bool SharePowerButtons { get => Sharing.PowerButtons; set => Edit(Sharing with { PowerButtons = value }); }

    public bool ShareQuickActions { get => Sharing.QuickActions; set => Edit(Sharing with { QuickActions = value }); }

    public bool VolumeAsDimmer
    {
        get => Sharing.Volume == MatterVolume.Dimmer;
        set => Edit(Sharing with { Volume = value ? MatterVolume.Dimmer : MatterVolume.Speaker });
    }

    public MatterSharing Sharing => _settings.Sharing;

    public bool IsEntityExcluded(string entityId) => Sharing.IsExcluded(entityId);

    public void SetEntityExcluded(string entityId, bool excluded)
    {
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        if (Sharing.IsExcluded(entityId) == excluded)
        {
            return;
        }

        var next = excluded
            ? Sharing.ExcludedEntities.Append(entityId)
            : Sharing.ExcludedEntities.Where(id => !string.Equals(id, entityId, StringComparison.Ordinal));
        IReadOnlyList<string> list = [.. next.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        Edit(Sharing with { ExcludedEntities = list }, nameof(Sharing));
    }

    /// <summary>The network interfaces there are, and the chosen one even when it is not there now.</summary>
    public IReadOnlyList<MatterNetworkOption> Networks
    {
        get => _networks;
        private set => SetProperty(ref _networks, value);
    }

    public MatterNetworkOption? Network
    {
        get => Networks.FirstOrDefault(option => option.Name.Equals(_settings.NetworkInterface, StringComparison.OrdinalIgnoreCase)) ?? Networks[0];

        // A list says null while its items are exchanged, which is nobody's choice.
        set
        {
            if (value is not null)
            {
                Edit(_settings with { NetworkInterface = value.Name });
            }
        }
    }

    public MatterSettings ToSettings() =>
        _settings with { DeviceName = _settings.DeviceName.Trim(), NetworkInterface = _settings.NetworkInterface.Trim() };

    /// <summary>Shows the settings as they are saved.</summary>
    public void Apply(MatterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        Networks = NetworksWith(settings.NetworkInterface);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>What saving would be refused for; <see langword="null"/> when nothing.</summary>
    public string? Validate() =>
        !MatterDevices.FitsName(_settings.DeviceName.Trim())
            ? Loc.Format("Validation_MatterName", MatterDevices.MaxNameBytes)
            : _settings.Port is < 1024 or > 65535 ? Loc.Get("Validation_MatterPort") : null;

    private static List<MatterNetworkOption> NetworksWith(string chosen)
    {
        var networks = new List<MatterNetworkOption> { new(string.Empty, Loc.Get("Matter_NetworkAutomatic")) };
        networks.AddRange(LocalNetworks.List().Select(network => new MatterNetworkOption(network.Name, $"{network.Name} ({network.Description})")));
        if (chosen.Length > 0 && !networks.Exists(option => option.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase)))
        {
            networks.Add(new MatterNetworkOption(chosen, Loc.Format("Matter_NetworkMissing", chosen)));
        }

        return networks;
    }

    private void Edit(MatterSharing sharing, [CallerMemberName] string? propertyName = null) =>
        Edit(_settings with { Sharing = sharing }, propertyName);

    private void Edit(MatterSettings settings, [CallerMemberName] string? propertyName = null)
    {
        if (settings != _settings)
        {
            _settings = settings;
            OnPropertyChanged(propertyName);
            _changed();
        }
    }
}
