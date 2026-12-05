using System.Collections.ObjectModel;
using System.Windows.Input;
using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Core.Updates;
using HADA.Ipc;
using HADA.Presentation.Localization;
using HADA.Presentation.Mvvm;

namespace HADA.Presentation.ViewModels;

/// <summary>
/// Matter's page: whether the computer is shared through Matter, adding it to an app, the apps it is in, and what
/// which app shows of it.
/// </summary>
public sealed class MatterViewModel : ObservableObject
{
    private static readonly Uri Guide = new(
        HadaReleases.Site, $"blob/main/docs/home-assistant/matter{(Loc.Culture.TwoLetterISOLanguageName == "pl" ? ".pl" : string.Empty)}.md");

    private readonly ServiceControlClient _client;
    private readonly IDesktop _desktop;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _copiedResetDelay;
    private readonly AsyncCommand _openPairingCommand;
    private readonly AsyncCommand _closePairingCommand;
    private readonly RelayCommand _resetCommand;
    private readonly AsyncCommand _confirmResetCommand;
    private readonly RelayCommand _cancelResetCommand;
    private MatterStatus _status = new(IsIncluded: true, EngineConnectionState.Disconnected, null, []);
    private IReadOnlyList<EntityStatus> _entities = [];
    private MatterSharing? _shownSharing;
    private bool _hasStatus;
    private bool _hasEntities;
    private bool? _shownIsOn;
    private bool _isConfirmingReset;
    private bool _codeCopied;
    private CancellationTokenSource? _copiedReset;
    private string _summary = string.Empty;

    public MatterViewModel(ServiceControlClient client, SettingsViewModel settings, IDesktop desktop)
        : this(client, settings, desktop, () => DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2))
    {
    }

    internal MatterViewModel(
        ServiceControlClient client,
        SettingsViewModel settings,
        IDesktop desktop,
        Func<DateTimeOffset> now,
        TimeSpan copiedResetDelay)
    {
        _client = client;
        _desktop = desktop;
        _now = now;
        _copiedResetDelay = copiedResetDelay;
        Settings = settings;
        _openPairingCommand = new AsyncCommand(
            () => RunAsync(MatterAction.OpenPairing), () => Settings.IsElevated && _status.State == EngineConnectionState.Connected);
        _closePairingCommand = new AsyncCommand(() => RunAsync(MatterAction.ClosePairing), () => Settings.IsElevated);
        _resetCommand = new RelayCommand(() => IsConfirmingReset = true, CanReset);
        _cancelResetCommand = new RelayCommand(() => IsConfirmingReset = false);
        _confirmResetCommand = new AsyncCommand(ConfirmResetAsync, CanReset);
        OpenGuideCommand = new RelayCommand(() => desktop.OpenInBrowser(Guide));
        CopyCodeCommand = new RelayCommand(CopyCode);
        settings.SnapshotApplied += (_, _) => ShowState();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SettingsViewModel.CanEdit))
            {
                foreach (var row in Reach)
                {
                    row.RefreshCanEdit();
                }
            }
        };

        // What is shown where follows the switches as they are pressed, before they are saved.
        settings.Matter.PropertyChanged += (_, _) =>
        {
            if (Form.Sharing != _shownSharing)
            {
                ShowReach();
            }
        };
    }

    public SettingsViewModel Settings { get; }

    public MatterFormViewModel Form => Settings.Matter;

    /// <summary>This copy of HADA came without what Matter needs, as a build made while developing does.</summary>
    public bool IsMissing => !_status.IsIncluded;

    public bool IsOn => Settings.SavedMatter.Enabled;

    public string StateText { get; private set; } = Loc.Get("Matter_StateOff");

    public string StateDetail { get; private set; } = string.Empty;

    public bool HasStateDetail => StateDetail.Length > 0;

    public StatusKind StateKind { get; private set; } = StatusKind.Neutral;

    /// <summary>What has to let the apps through to this computer.</summary>
    public string NetworkHint { get; } = Loc.Get(OperatingSystem.IsWindows() ? "Matter_Before3" : "Matter_Before3_Unix");

    public InfoBarViewModel Feedback { get; } = new();

    /// <summary>Whether adding to an app can be started: it runs, and is not being added already.</summary>
    public bool CanStartPairing => _status.State == EngineConnectionState.Connected && !IsPairing;

    public bool IsPairing => _status.PairingOpenUntil is not null;

    /// <summary>Whether the codes are there to be shown; only an administrator's window is told them.</summary>
    public bool ShowsCodes => IsPairing && _status.QrCode is { Length: > 0 };

    public bool HidesCodes => IsPairing && !ShowsCodes;

    /// <summary>What the QR code contains.</summary>
    public string QrText => _status.QrCode ?? string.Empty;

    /// <summary>The number to type in instead, in the groups apps show it in: 3497-011-2332.</summary>
    public string ManualCode => _status.ManualCode is { Length: 11 } code ? $"{code[..4]}-{code[4..7]}-{code[7..]}" : _status.ManualCode ?? string.Empty;

    public string PairingText
    {
        get
        {
            if (_status.PairingOpenUntil is not { } until)
            {
                return string.Empty;
            }

            var untilTime = until.ToLocalTime().ToString("t", Loc.Culture);
            var remaining = until - _now();
            return remaining < TimeSpan.FromMinutes(1)
                ? Loc.Format("Matter_PairingLessThanMinute", untilTime)
                : Loc.Format("Matter_PairingRemaining", (int)remaining.TotalMinutes, untilTime);
        }
    }

    public bool CodeCopied
    {
        get => _codeCopied;
        private set
        {
            if (SetProperty(ref _codeCopied, value))
            {
                OnPropertyChanged(nameof(CopyCodeText));
            }
        }
    }

    public string CopyCodeText => Loc.Get(CodeCopied ? "Matter_PairCopied" : "Matter_PairCopy");

    public bool IsConfirmingReset
    {
        get => _isConfirmingReset;
        private set => SetProperty(ref _isConfirmingReset, value);
    }

    public ObservableCollection<MatterAppViewModel> Apps { get; } = [];

    public bool HasNoApps => Apps.Count == 0;

    /// <summary>The apps, as the headings of the columns of <see cref="Reach"/>.</summary>
    public IReadOnlyList<string> AppNames { get; } = [.. MatterDevices.Apps.Select(app => Loc.Get($"Matter_App_{app}"))];

    /// <summary>Every entity that is switched on, with what it is in Matter and which apps show it.</summary>
    public ObservableCollection<MatterReachViewModel> Reach { get; } = [];

    /// <summary>One line per app: what it does not show. Read faster than the table.</summary>
    public ObservableCollection<ReachNote> Missing { get; } = [];

    /// <summary>How many of the entities can be seen through Matter at all.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    public ICommand OpenPairingCommand => _openPairingCommand;

    public ICommand ClosePairingCommand => _closePairingCommand;

    public ICommand OpenGuideCommand { get; }

    public ICommand CopyCodeCommand { get; }

    public ICommand ResetCommand => _resetCommand;

    public ICommand ConfirmResetCommand => _confirmResetCommand;

    public ICommand CancelResetCommand => _cancelResetCommand;

    /// <summary>Takes in what the service says, every few seconds.</summary>
    public void Update(MatterStatus matter, IReadOnlyList<EntityStatus> entities)
    {
        ArgumentNullException.ThrowIfNull(matter);
        ArgumentNullException.ThrowIfNull(entities);
        var statusChanged = !_hasStatus || !StatusEquals(_status, matter) || _shownIsOn != IsOn;
        var entitiesChanged = !_hasEntities || !EntitiesEqual(_entities, entities) || _shownSharing != Form.Sharing;
        _hasStatus = true;
        _hasEntities = true;
        _status = matter;
        _entities = entities;

        if (statusChanged)
        {
            CollectionSync.Sync(
                Apps,
                matter.Apps,
                app => app.Index.ToString(Loc.Culture),
                row => row.Id,
                id => new MatterAppViewModel(id, index => RunAsync(MatterAction.RemoveApp, index), () => Settings.IsElevated),
                (row, app) => row.Update(app));
            ShowState();
        }
        else if (IsPairing)
        {
            OnPropertyChanged(nameof(PairingText));
        }

        if (entitiesChanged)
        {
            ShowReach();
        }
    }

    /// <summary>Updates the entity list without polling Matter status while Matter is off.</summary>
    public void UpdateEntities(IReadOnlyList<EntityStatus> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (!_hasEntities || !EntitiesEqual(_entities, entities) || _shownSharing != Form.Sharing)
        {
            _hasEntities = true;
            _entities = entities;
            ShowReach();
        }
    }

    private bool CanReset() => Settings.IsElevated && (IsOn || _status.State != EngineConnectionState.Disconnected);

    private async Task ConfirmResetAsync()
    {
        IsConfirmingReset = false;
        await RunAsync(MatterAction.Reset);
    }

    private void CopyCode()
    {
        _desktop.CopyText(_status.ManualCode ?? string.Empty);
        CodeCopied = true;
        _ = ResetCodeCopiedAsync();
    }

    private async Task ResetCodeCopiedAsync()
    {
        _copiedReset?.Cancel();
        _copiedReset?.Dispose();
        var cts = new CancellationTokenSource();
        _copiedReset = cts;
        try
        {
            await Task.Delay(_copiedResetDelay, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                CodeCopied = false;
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by another copy or pairing closed.
        }
    }

    private static bool StatusEquals(MatterStatus a, MatterStatus b) =>
        a.IsIncluded == b.IsIncluded
        && a.State == b.State
        && string.Equals(a.Issue, b.Issue, StringComparison.Ordinal)
        && a.PairingOpenUntil == b.PairingOpenUntil
        && string.Equals(a.QrCode, b.QrCode, StringComparison.Ordinal)
        && string.Equals(a.ManualCode, b.ManualCode, StringComparison.Ordinal)
        && string.Equals(a.Network, b.Network, StringComparison.Ordinal)
        && a.Apps.SequenceEqual(b.Apps);

    private static bool EntitiesEqual(IReadOnlyList<EntityStatus> a, IReadOnlyList<EntityStatus> b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].IsEnabled != b[i].IsEnabled
                || !string.Equals(a[i].Entity.Id, b[i].Entity.Id, StringComparison.Ordinal)
                || !string.Equals(a[i].Entity.Name, b[i].Entity.Name, StringComparison.Ordinal)
                || a[i].Entity.Kind != b[i].Entity.Kind
                || !string.Equals(a[i].Entity.DeviceClass, b[i].Entity.DeviceClass, StringComparison.Ordinal)
                || !string.Equals(a[i].Entity.UnitOfMeasurement, b[i].Entity.UnitOfMeasurement, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private async Task RunAsync(MatterAction action, int? app = null)
    {
        Feedback.Close();
        try
        {
            var result = await _client.RunMatterActionAsync(action, app);
            if (!result.Success)
            {
                Feedback.Show(Loc.Get("Matter_FailedTitle"), result.Message ?? string.Empty, Severity.Error);
                return;
            }

            // Shown at once, and not with the next refresh: a code is waited for.
            for (var round = 0; round < 10; round++)
            {
                Update(await _client.GetMatterStatusAsync(), _entities);
                if (action != MatterAction.OpenPairing || IsPairing)
                {
                    return;
                }

                await Task.Delay(200);
            }
        }
        catch (Exception ex) when (ServiceErrors.IsExpected(ex))
        {
            Feedback.Show(Loc.Get("Matter_FailedTitle"), ServiceErrors.Describe(ex), Severity.Error);
        }
    }

    private void ShowState()
    {
        var detail = _status.Issue is { Length: > 0 } issue ? Loc.TryGet($"Issue_{issue}") ?? Loc.Format("Issue_other", issue) : string.Empty;
        (StateText, StateKind, StateDetail) = (IsOn, _status.State) switch
        {
            (false, _) => (Loc.Get("Matter_StateOff"), StatusKind.Neutral, string.Empty),
            (_, EngineConnectionState.Connected) when _status.Apps.Count == 0 => (Loc.Get("Matter_StateNotPaired"), StatusKind.Warning, detail),
            (_, EngineConnectionState.Connected) =>
                (Loc.Format("Matter_StatePaired", _status.Apps.Count), detail.Length > 0 ? StatusKind.Warning : StatusKind.Success, detail),
            (_, EngineConnectionState.Faulted) => (Loc.Get("Matter_StateFailed"), StatusKind.Error, detail),
            _ => (Loc.Get("Matter_StateStarting"), StatusKind.Warning, detail),
        };

        _shownIsOn = IsOn;
        if (!IsPairing && CodeCopied)
        {
            _copiedReset?.Cancel();
            CodeCopied = false;
        }

        if (!CanReset() && IsConfirmingReset)
        {
            IsConfirmingReset = false;
        }

        _openPairingCommand.RaiseCanExecuteChanged();
        _closePairingCommand.RaiseCanExecuteChanged();
        _resetCommand.RaiseCanExecuteChanged();
        _confirmResetCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(string.Empty);
    }

    private void ShowReach()
    {
        var sharing = Form.Sharing;
        var enabled = _entities.Where(entity => entity.IsEnabled).ToList();
        CollectionSync.Sync(
            Reach,
            enabled,
            entity => entity.Entity.Id,
            row => row.Id,
            id => new MatterReachViewModel(id, Form, () => Settings.CanEdit),
            (row, entity) => row.Update(entity.Entity, sharing));

        var shared = enabled.Count(entity => MatterDevices.IsShared(entity.Entity, sharing));
        Summary = Loc.Format("Matter_Summary", shared, enabled.Count);

        var lines = MatterDevices.Apps
            .Select(app => new ReachNote(Loc.Get($"Matter_App_{app}"), DescribeMissing(app, enabled, sharing)))
            .ToList();
        _shownSharing = sharing;
        if (!lines.SequenceEqual(Missing))
        {
            Missing.Clear();
            foreach (var line in lines)
            {
                Missing.Add(line);
            }
        }
    }

    /// <summary>The names of what an app does not show, though it is switched on and shared as far as it can be.</summary>
    private static string DescribeMissing(MatterApp app, List<EntityStatus> entities, MatterSharing sharing)
    {
        List<string> Named(MatterReach reach) =>
            [.. entities
                .Where(entity => MatterDevices.KindOf(entity.Entity, sharing.Volume) == MatterKind.None || MatterDevices.IsShared(entity.Entity, sharing))
                .Where(entity => MatterDevices.ReachOf(MatterDevices.KindOf(entity.Entity, sharing.Volume), app) == reach)
                .Select(entity => entity.Entity.Name)
                .Order(StringComparer.CurrentCultureIgnoreCase)];

        var missing = Named(MatterReach.No);
        var unsure = Named(MatterReach.Unconfirmed);
        var text = missing.Count == 0 ? Loc.Get("Matter_MissingNothing") : Loc.Format("Matter_Missing", missing.Count, string.Join(", ", missing));
        return unsure.Count == 0 ? text : $"{text} {Loc.Format("Matter_Unsure", string.Join(", ", unsure))}";
    }
}

/// <summary>An app the computer was added to. Removing it is asked twice: the app forgets the computer, with all that was set up there.</summary>
public sealed class MatterAppViewModel : ObservableObject
{
    // Who makes the apps, by the numbers the Matter standard gives its members.
    private static readonly Dictionary<int, string> Vendors = new()
    {
        [0x6006] = "Google Home",
        [0x1217] = "Amazon Alexa",
        [0x1349] = "Apple Home",
        [0x1384] = "Apple Keychain",
        [0x10E1] = "SmartThings",
        [0x134B] = "Home Assistant",
        [0x115F] = "Aqara Home",
        [0x117C] = "IKEA Home smart",
        [0x102E] = "LG ThinQ",
        [TuyaVendorId] = "Smart Life (Tuya)",
    };

    /// <summary>Tuya's apps, such as Smart Life, which add a bridge but do not support one.</summary>
    private const int TuyaVendorId = 0x125D;

    private string _name = string.Empty;
    private string _warning = string.Empty;
    private bool _isConfirming;

    public MatterAppViewModel(string id, Func<int, Task> remove, Func<bool> canRemove)
    {
        Id = id;
        RemoveCommand = new RelayCommand(() => IsConfirming = true, canRemove);
        CancelCommand = new RelayCommand(() => IsConfirming = false);
        ConfirmCommand = new AsyncCommand(() => remove(int.Parse(id, Loc.Culture)), canRemove);
    }

    public string Id { get; }

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>That the computer does not work in this app, though the app has it.</summary>
    public string Warning
    {
        get => _warning;
        private set
        {
            if (SetProperty(ref _warning, value))
            {
                OnPropertyChanged(nameof(HasWarning));
            }
        }
    }

    public bool HasWarning => Warning.Length > 0;

    public bool IsConfirming
    {
        get => _isConfirming;
        private set => SetProperty(ref _isConfirming, value);
    }

    public ICommand RemoveCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand ConfirmCommand { get; }

    public void Update(MatterAppStatus app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var vendor = Vendors.TryGetValue(app.VendorId, out var known) ? known : Loc.Format("Matter_UnknownApp", $"0x{app.VendorId:X4}");
        Name = app.Label.Trim() is { Length: > 0 } label && label != vendor ? $"{vendor} ({label})" : vendor;
        Warning = app.VendorId == TuyaVendorId ? Loc.Get("Matter_TuyaWarning") : string.Empty;
    }
}

/// <summary>Whether one app shows one entity, as a mark in the table.</summary>
public sealed record MatterMark(string Text, string Description, bool IsNo);

/// <summary>An entity in the table of what is seen where.</summary>
public sealed class MatterReachViewModel(string id, MatterFormViewModel form, Func<bool> canEdit) : ObservableObject
{
    private string _name = string.Empty;
    private string _kind = string.Empty;
    private IReadOnlyList<MatterMark> _marks = [];
    private bool _isShared = true;
    private bool _canToggle;

    public string Id { get; } = id;

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>What it is in Matter, e.g. "Speaker", or that it is nothing there.</summary>
    public string Kind
    {
        get => _kind;
        private set => SetProperty(ref _kind, value);
    }

    /// <summary>One per app, in the order of <see cref="MatterDevices.Apps"/>.</summary>
    public IReadOnlyList<MatterMark> Marks
    {
        get => _marks;
        private set => SetProperty(ref _marks, value);
    }

    public bool IsShared
    {
        get => _isShared;
        private set
        {
            if (SetProperty(ref _isShared, value))
            {
                OnPropertyChanged(nameof(IsIncluded));
            }
        }
    }

    /// <summary>Whether this entity can be toggled individually: Matter has a kind for it and its category is on.</summary>
    public bool CanToggle
    {
        get => _canToggle;
        private set => SetProperty(ref _canToggle, value);
    }

    public bool CanEdit => canEdit();

    /// <summary>Whether this entity is included in Matter; unchecking excludes it while leaving its category on.</summary>
    public bool IsIncluded
    {
        get => IsShared;
        set
        {
            if (CanToggle && value != IsShared)
            {
                form.SetEntityExcluded(Id, !value);
                if (IsShared != value && form.IsEntityExcluded(Id) == !value)
                {
                    IsShared = value;
                }
            }
        }
    }

    public void RefreshCanEdit() => OnPropertyChanged(nameof(CanEdit));

    public void Update(EntityDescriptor entity, MatterSharing sharing)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(sharing);
        var kind = MatterDevices.KindOf(entity, sharing.Volume);
        Name = entity.Name;
        CanToggle = kind != MatterKind.None && MatterDevices.IsSharedByCategory(entity, sharing);
        IsShared = MatterDevices.IsShared(entity, sharing);

        // Exchanged only when another, so that a list that was not changed is not drawn anew.
        Kind = kind != MatterKind.None && !IsShared ? Loc.Get("Matter_NotShared") : Loc.Get($"Matter_Kind_{kind}");
        IReadOnlyList<MatterMark> marks =
            [.. MatterDevices.Apps.Select(app => MarkOf(app, kind == MatterKind.None || !IsShared ? MatterReach.No : MatterDevices.ReachOf(kind, app)))];
        if (!marks.SequenceEqual(Marks))
        {
            Marks = marks;
        }
    }

    private static MatterMark MarkOf(MatterApp app, MatterReach reach)
    {
        var name = Loc.Get($"Matter_App_{app}");
        return reach switch
        {
            MatterReach.Yes => new MatterMark("✓", Loc.Format("Matter_MarkYes", name), IsNo: false),
            MatterReach.Unconfirmed => new MatterMark("?", Loc.Format("Matter_MarkUnsure", name), IsNo: false),
            _ => new MatterMark("–", Loc.Format("Matter_MarkNo", name), IsNo: true),
        };
    }
}
