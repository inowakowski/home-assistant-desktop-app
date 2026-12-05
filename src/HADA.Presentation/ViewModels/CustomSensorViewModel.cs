using System.IO;
using System.Windows.Input;
using HADA.Core;
using HADA.Ipc;
using HADA.Presentation.Localization;
using HADA.Presentation.Mvvm;

namespace HADA.Presentation.ViewModels;

public sealed record CustomSensorTypeOption(CustomSensorType Type, string Label);

/// <summary>A connected USB device offered for a "device is connected" sensor.</summary>
public sealed record UsbDeviceOption(string MatchId, string Name)
{
    /// <summary>Names alone are often generic ("USB hub"), so the id is shown too.</summary>
    public string Label => $"{Name}  ·  {MatchId}";
}

/// <summary>An installed or running app offered for a "program is running" sensor or "start a program" button.</summary>
public sealed record AppPickerOption(string Name, string Value, string Detail)
{
    public string Label => string.IsNullOrEmpty(Detail) ? Name : $"{Name}  ·  {Detail}";
}

/// <summary>One editable custom sensor on the Custom sensors page. Edits the pending settings, not the service directly.</summary>
public sealed class CustomSensorViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly IDesktop _desktop;
    private string _id;
    private string _name;
    private CustomSensorType _type;
    private string _value;
    private string _unit;
    private double? _intervalSeconds;
    private IReadOnlyList<UsbDeviceOption>? _connectedDevices;
    private IReadOnlyList<AppPickerOption>? _availableApps;

    /// <param name="changed">Called after every edit, so the owner can update its unsaved-changes state.</param>
    public CustomSensorViewModel(CustomSensorDefinition definition, Action changed, Action<CustomSensorViewModel> remove, IDesktop desktop)
    {
        _changed = changed;
        _desktop = desktop;
        _id = definition.Id;
        _name = definition.Name;
        _type = definition.Type;
        _value = definition.Value;
        _unit = definition.Unit;
        _intervalSeconds = definition.IntervalSeconds;
        RemoveCommand = new RelayCommand(() => remove(this));
        BrowseProgramCommand = new AsyncCommand(BrowseProgramAsync);
    }

    public static IReadOnlyList<CustomSensorTypeOption> TypeOptions { get; } =
    [
        new(CustomSensorType.Text, Loc.Get("Custom_TypeText")),
        new(CustomSensorType.ProcessRunning, Loc.Get("Custom_TypeProcess")),
        new(CustomSensorType.PowerShell, Loc.Get(OperatingSystem.IsWindows() ? "Custom_TypePowerShell" : "Custom_TypeShell")),
        new(CustomSensorType.DeviceConnected, Loc.Get("Custom_TypeDevice")),
        new(CustomSensorType.CommandButton, Loc.Get(OperatingSystem.IsWindows() ? "Custom_TypeCommandButton" : "Custom_TypeShellButton")),
        new(CustomSensorType.LaunchButton, Loc.Get("Custom_TypeLaunchButton")),
        new(CustomSensorType.KeysButton, Loc.Get("Custom_TypeKeysButton")),
        new(CustomSensorType.QuickAction, Loc.Get("Custom_TypeQuickAction")),
    ];

    /// <summary>What the page says about these: commands run by PowerShell on Windows, and by <c>sh</c> as the user elsewhere.</summary>
    public static string Subtitle { get; } = Loc.Get(OperatingSystem.IsWindows() ? "Custom_Subtitle" : "Custom_SubtitleUnix");

    public static string CommandsNote { get; } = Loc.Get(OperatingSystem.IsWindows() ? "Custom_PowerShellNote" : "Custom_ShellNote");

    public static string ButtonsNote { get; } = Loc.Get(
        OperatingSystem.IsWindows() ? "Custom_ButtonNote" : OperatingSystem.IsMacOS() ? "Custom_ButtonNoteMacOS" : "Custom_ButtonNoteUnix");

    /// <summary>Shortcuts of quick actions are listened for on Windows and macOS, and on Linux in an X11 session.</summary>
    public static string QuickActionsNote { get; } = Loc.Get(
        OperatingSystem.IsWindows() ? "Custom_QuickActionNote" : OperatingSystem.IsMacOS() ? "Custom_QuickActionNoteMacOS" : "Custom_QuickActionNoteUnix");

    public double MinInterval => CustomSensorDefinition.MinIntervalSeconds;

    public double MaxInterval => CustomSensorDefinition.MaxIntervalSeconds;

    public ICommand RemoveCommand { get; }

    public ICommand BrowseProgramCommand { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value))
            {
                OnPropertyChanged(nameof(IdPlaceholder));
            }
        }
    }

    /// <summary>Empty means "derive it from the name", which the placeholder previews.</summary>
    public string Id
    {
        get => _id;
        set => Set(ref _id, value);
    }

    public string IdPlaceholder =>
        CustomSensorDefinition.ToId(Name) is { Length: > 0 } derived ? derived : Loc.Get("Custom_IdAuto");

    public CustomSensorType Type
    {
        get => _type;
        set
        {
            if (Set(ref _type, value))
            {
                _availableApps = null;
                OnPropertyChanged(nameof(ValueLabel));
                OnPropertyChanged(nameof(ValuePlaceholder));
                OnPropertyChanged(nameof(ShowsUnit));
                OnPropertyChanged(nameof(ShowsInterval));
                OnPropertyChanged(nameof(ShowsDevicePicker));
                OnPropertyChanged(nameof(ShowsAppPicker));
                OnPropertyChanged(nameof(AppPickerLabel));
                OnPropertyChanged(nameof(AvailableApps));
                OnPropertyChanged(nameof(SelectedApp));
            }
        }
    }

    public string Value
    {
        get => _value;
        set
        {
            if (Set(ref _value, value))
            {
                OnPropertyChanged(nameof(SelectedDevice));
                OnPropertyChanged(nameof(SelectedApp));
            }
        }
    }

    public bool ShowsDevicePicker => Type == CustomSensorType.DeviceConnected;

    public bool ShowsAppPicker => Type is CustomSensorType.ProcessRunning or CustomSensorType.LaunchButton;

    public string AppPickerLabel => Loc.Get(Type == CustomSensorType.ProcessRunning ? "Custom_ProcessPicker" : "Custom_AppPicker");

    /// <summary>Installed (and for process sensors, running) applications; read when first shown and refreshed on open.</summary>
    public IReadOnlyList<AppPickerOption> AvailableApps => _availableApps ??= BuildAppOptions();

    /// <summary>Picking an app fills in its path or process name, and its display name when the entity has none yet.</summary>
    public AppPickerOption? SelectedApp
    {
        get => AvailableApps.FirstOrDefault(app => string.Equals(app.Value, Value.Trim(), StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value is null)
            {
                return;
            }

            Value = value.Value;
            if (string.IsNullOrWhiteSpace(Name))
            {
                Name = value.Name;
            }
        }
    }

    /// <summary>Called when the app list is opened, so newly started or installed apps appear.</summary>
    public void RefreshApps()
    {
        _availableApps = null;
        OnPropertyChanged(nameof(AvailableApps));
        OnPropertyChanged(nameof(SelectedApp));
    }

    private async Task BrowseProgramAsync()
    {
        var picked = await _desktop.BrowseProgramAsync();
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        var fileName = Path.GetFileNameWithoutExtension(picked);
        if (Type == CustomSensorType.ProcessRunning)
        {
            Value = fileName;
        }
        else
        {
            Value = QuoteIfNeeded(picked);
        }

        if (string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(fileName))
        {
            Name = fileName;
        }
    }

    private IReadOnlyList<AppPickerOption> BuildAppOptions()
    {
        if (Type == CustomSensorType.ProcessRunning)
        {
            var runningTag = Loc.Get("Custom_AppRunningTag");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var options = new List<AppPickerOption>();

            foreach (var app in _desktop.RunningApps())
            {
                if (seen.Add(app.ProcessName))
                {
                    options.Add(new AppPickerOption(app.Name, app.ProcessName, $"{app.ProcessName} ({runningTag})"));
                }
            }

            foreach (var app in _desktop.InstalledApps())
            {
                if (seen.Add(app.ProcessName))
                {
                    options.Add(new AppPickerOption(app.Name, app.ProcessName, app.ProcessName));
                }
            }

            return options;
        }

        if (Type == CustomSensorType.LaunchButton)
        {
            return
            [
                .. _desktop.InstalledApps()
                    .Where(app => app.Path.Length > 0)
                    .Select(app => new AppPickerOption(app.Name, QuoteIfNeeded(app.Path), app.Path)),
            ];
        }

        return [];
    }

    private static string QuoteIfNeeded(string path) =>
        path.Contains(' ', StringComparison.Ordinal) && !path.StartsWith('"') ? $"\"{path}\"" : path;

    /// <summary>USB devices connected right now; read when first shown and again by <see cref="RefreshDevices"/>.</summary>
    public IReadOnlyList<UsbDeviceOption> ConnectedDevices =>
        _connectedDevices ??= _desktop.ConnectedUsbDevices();

    /// <summary>Picking a device fills in its id, and its name when the sensor has none yet.</summary>
    public UsbDeviceOption? SelectedDevice
    {
        get => ConnectedDevices.FirstOrDefault(device => string.Equals(device.MatchId, Value.Trim(), StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value is null)
            {
                return;
            }

            Value = value.MatchId;
            if (string.IsNullOrWhiteSpace(Name))
            {
                Name = value.Name;
            }
        }
    }

    /// <summary>Called when the list is opened, so a device plugged in a moment ago is in it.</summary>
    public void RefreshDevices()
    {
        _connectedDevices = null;
        OnPropertyChanged(nameof(ConnectedDevices));
        OnPropertyChanged(nameof(SelectedDevice));
    }

    public string Unit
    {
        get => _unit;
        set => Set(ref _unit, value);
    }

    public double? IntervalSeconds
    {
        get => _intervalSeconds;
        set => Set(ref _intervalSeconds, value);
    }

    public string ValueLabel => Loc.Get(Type switch
    {
        CustomSensorType.ProcessRunning => "Custom_ValueProcess",
        CustomSensorType.PowerShell => "Custom_ValuePowerShell",
        CustomSensorType.DeviceConnected => "Custom_ValueDevice",
        CustomSensorType.CommandButton => "Custom_ValueCommandButton",
        CustomSensorType.LaunchButton => "Custom_ValueLaunchButton",
        CustomSensorType.KeysButton => "Custom_ValueKeysButton",
        CustomSensorType.QuickAction => OperatingSystem.IsLinux() ? "Custom_ValueQuickActionLinux" : "Custom_ValueQuickAction",
        _ => "Custom_ValueText",
    });

    public string ValuePlaceholder => (Type, OperatingSystem.IsWindows()) switch
    {
        (CustomSensorType.ProcessRunning, _) => "chrome",
        (CustomSensorType.PowerShell, true) => "(Get-Process).Count",
        (CustomSensorType.PowerShell, false) => "ls ~/Downloads | wc -l",
        (CustomSensorType.DeviceConnected, _) => "VID_0BDA&PID_8153",
        (CustomSensorType.CommandButton, true) => "Restart-Service Spooler",
        (CustomSensorType.CommandButton, false) => "systemctl --user restart pipewire",
        (CustomSensorType.KeysButton, _) => "Ctrl+Shift+M",
        (CustomSensorType.QuickAction, _) => "Ctrl+Alt+L",
        (CustomSensorType.LaunchButton, true) => "\"C:\\Program Files\\App\\app.exe\" --option",
        (CustomSensorType.LaunchButton, false) => "firefox https://www.home-assistant.io",
        _ => string.Empty,
    };

    /// <summary>A process is running or not, a device connected or not; there is nothing to measure.</summary>
    public bool ShowsUnit => Type is CustomSensorType.Text or CustomSensorType.PowerShell;

    /// <summary>A fixed text is sent once, and a button waits to be pressed; there is nothing to repeat.</summary>
    public bool ShowsInterval =>
        Type is CustomSensorType.ProcessRunning or CustomSensorType.PowerShell or CustomSensorType.DeviceConnected;

    public CustomSensorDefinition ToDefinition() => new CustomSensorDefinition
    {
        Id = Id,
        Name = Name,
        Type = Type,
        Value = Value,
        Unit = Unit,
        IntervalSeconds = (int)Math.Round(IntervalSeconds ?? CustomSensorDefinition.DefaultIntervalSeconds),
    }.Normalize();

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, value, propertyName))
        {
            return false;
        }

        _changed();
        return true;
    }
}
