using System.Collections.ObjectModel;
using System.Windows.Input;
using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Ipc;
using HADA.Presentation;
using HADA.Presentation.Localization;
using HADA.Presentation.Mvvm;

namespace HADA.Presentation.ViewModels;

public sealed class OverviewViewModel : ObservableObject
{
    private const string MqttEngineName = "mqtt";
    private const string HomeAssistantEngineName = "websocket";
    private const string MatterEngineName = "matter";

    /// <summary>Matter runs, and the computer is in no app yet: something to do, and nothing wrong.</summary>
    private const string NotPairedIssue = "matter_not_paired";

    private readonly Action<string> _navigate;
    private readonly StatusCardViewModel _service;
    private readonly List<StatusCardViewModel> _mqtt = [];
    private readonly List<StatusCardViewModel> _homeAssistant = [];
    private readonly List<StatusCardViewModel> _matter = [];
    private readonly StatusCardViewModel _tray;
    private string? _servers;
    private bool _hasNoEntities = true;
    private string _serviceVersion = string.Empty;
    private Dictionary<string, (EngineStatus Engine, StatusCardViewModel Card)> _states = [];
    private bool _isReachable;

    /// <param name="navigate">
    /// Opens the page a status card is about: <c>logs</c>, <c>connections</c>, <c>connections#mqtt=</c> and a
    /// server's id, <c>connections#ha</c>, <c>connections#ha=</c> and a server's id, or <c>entities</c>, as
    /// <see cref="MainViewModel.NavigationRequested"/> takes them.
    /// </param>
    public OverviewViewModel(Action<string> navigate)
    {
        _navigate = navigate;
        _service = new(Loc.Get("Card_Service"), Glyph.Server, Loc.Get("Card_OpenLogs"), () => navigate("logs"));
        _tray = new(Loc.Get("Card_Tray"), Glyph.WindowApps, Loc.Get("Card_OpenEntities"), () => navigate("entities"));
        Attention = new AttentionViewModel(navigate);
        ShowServers(
            [new EngineStatus(MqttEngineName, false, EngineConnectionState.Disconnected)],
            [new EngineStatus(HomeAssistantEngineName, false, EngineConnectionState.Disconnected)]);
        SetUnavailable();
    }

    /// <summary>
    /// The service, one card per MQTT server, one per Home Assistant connected to directly, and the session sensors.
    /// </summary>
    public ObservableCollection<StatusCardViewModel> Cards { get; } = [];

    public ObservableCollection<EntityRowViewModel> Entities { get; } = [];

    /// <summary>
    /// The servers HADA is set up to reach, one group per way of connecting; a way without servers has no group.
    /// </summary>
    public ObservableCollection<ConnectionGroupViewModel> ConnectionGroups { get; } = [];

    public bool HasNoConnections => ConnectionGroups.Count == 0;

    /// <summary>Whether to say that no connection is set up: the service was reached and runs none.</summary>
    public bool ShowsNoConnections => _isReachable && HasNoConnections;

    /// <summary>Opens the Connections page.</summary>
    public ICommand ManageConnectionsCommand => new RelayCommand(() => _navigate("connections"));

    /// <summary>Opens the Connections page at adding a connection, for when there is none.</summary>
    public ICommand AddConnectionCommand => new RelayCommand(() => _navigate("connections#add"));

    /// <summary>The notice at the top, while a connection needs the user.</summary>
    public AttentionViewModel Attention { get; }

    /// <summary>The tray app's sensors of the desktop, told in one line.</summary>
    public StatusCardViewModel DesktopSensors => _tray;

    /// <summary>Raised after every refresh: the state of each server may have changed.</summary>
    public event EventHandler? StatesChanged;

    /// <summary>The computer HADA runs on, as the window names it at its top.</summary>
    public string ComputerName { get; } = Environment.MachineName;

    /// <summary>The service's card, whose state the window also shows next to <see cref="ComputerName"/>.</summary>
    public StatusCardViewModel Service => _service;

    /// <summary>The service's version, e.g. <c>1.6.0</c>; empty while the service cannot be reached.</summary>
    public string ServiceVersion
    {
        get => _serviceVersion;
        private set => SetProperty(ref _serviceVersion, value);
    }

    public bool HasNoEntities
    {
        get => _hasNoEntities;
        private set => SetProperty(ref _hasNoEntities, value);
    }

    public void Update(ServiceStatus status)
    {
        ServiceVersion = status.Version.Split('+')[0];
        _isReachable = true;
        _service.Set(
            Loc.Get("Status_Running"),
            StatusKind.Success,
            Loc.Format("Status_Version", status.Version.Split('+')[0], status.StartedAt.LocalDateTime));
        var servers = status.Engines.Where(engine => engine.Name == MqttEngineName).ToList();
        var homeAssistants = status.Engines.Where(engine => engine.Name == HomeAssistantEngineName).ToList();
        var matter = status.Engines.Where(engine => engine.Name == MatterEngineName).ToList();
        ShowServers(servers, homeAssistants);
        ShowMatter(matter);
        for (var i = 0; i < servers.Count; i++)
        {
            UpdateEngine(_mqtt[i], servers[i]);
        }

        for (var i = 0; i < homeAssistants.Count; i++)
        {
            UpdateEngine(_homeAssistant[i], homeAssistants[i]);
        }

        for (var i = 0; i < matter.Count; i++)
        {
            UpdateEngine(_matter[i], matter[i]);
        }

        ShowConnections(servers, homeAssistants, matter);

        var trayCount = status.SensorClients.Count;
        _tray.Set(
            trayCount > 0 ? Loc.Format("Tray_ClientsConnected", trayCount) : Loc.Get("Tray_NoClients"),
            trayCount > 0 ? StatusKind.Success : StatusKind.Warning,
            Loc.Get("Tray_ClientsDetail"));

        CollectionSync.Sync(
            Entities,
            status.Entities,
            entity => entity.Entity.Id,
            row => row.Id,
            id => new EntityRowViewModel(id),
            (row, entity) => row.Update(entity));
        HasNoEntities = Entities.Count == 0;
    }

    public void SetUnavailable()
    {
        ServiceVersion = string.Empty;
        _isReachable = false;
        _service.Set(Loc.Get("Status_NotRunning"), StatusKind.Error, Loc.Get("Status_NotRunningDetail"));
        foreach (var card in Cards.Where(card => card != _service))
        {
            card.Set("—", StatusKind.Neutral);
        }

        // Nothing is known about the connections while the service cannot be asked.
        _states = [];
        ConnectionGroups.Clear();
        OnPropertyChanged(nameof(HasNoConnections));
        OnPropertyChanged(nameof(ShowsNoConnections));
        Attention.Update([]);
        StatesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>How a server is doing as the service last told; <see langword="null"/> for one it does not run, such as one not saved yet.</summary>
    public (string Text, StatusKind Kind, string Detail)? StateOf(ConnectionWay way, string serverId) =>
        _states.TryGetValue(StateKey(way, serverId), out var state) && state.Engine.IsConfigured
            ? (state.Card.Text, state.Card.Kind, state.Card.Detail)
            : null;

    private static string StateKey(ConnectionWay way, string? serverId) => $"{way}:{serverId}";

    /// <summary>
    /// Groups the servers that are set up by the way they connect, and tells the notice which of them need the
    /// user: one that does not connect, and one connected but not doing all it is set up to do.
    /// </summary>
    private void ShowConnections(IReadOnlyList<EngineStatus> mqtt, IReadOnlyList<EngineStatus> homeAssistants, IReadOnlyList<EngineStatus> matter)
    {
        var states = new Dictionary<string, (EngineStatus Engine, StatusCardViewModel Card)>(StringComparer.Ordinal);
        var problems = new List<ConnectionProblem>();
        var groups = new List<(ConnectionWay Way, List<(EngineStatus Engine, StatusCardViewModel Card)> Servers)>();
        foreach (var (way, engines, cards) in (IEnumerable<(ConnectionWay, IReadOnlyList<EngineStatus>, List<StatusCardViewModel>)>)
            [
                (ConnectionWay.Mqtt, mqtt, _mqtt),
                (ConnectionWay.HomeAssistant, homeAssistants, _homeAssistant),
                (ConnectionWay.Matter, matter, _matter),
            ])
        {
            var configured = new List<(EngineStatus Engine, StatusCardViewModel Card)>();
            for (var i = 0; i < engines.Count; i++)
            {
                states[StateKey(way, engines[i].ServerId)] = (engines[i], cards[i]);
                if (!engines[i].IsConfigured)
                {
                    continue;
                }

                configured.Add((engines[i], cards[i]));
                if (engines[i].State == EngineConnectionState.Faulted
                    || (engines[i].State == EngineConnectionState.Connected && engines[i].Issue is { Length: > 0 } and not NotPairedIssue))
                {
                    var group = new ConnectionGroupViewModel(way);
                    problems.Add(new ConnectionProblem(
                        $"{StateKey(way, engines[i].ServerId)}\t{engines[i].State}\t{engines[i].Issue}",
                        ServerName(way, engines[i]),
                        way == ConnectionWay.Mqtt ? Loc.Get("Card_Mqtt") : group.Title,
                        cards[i].Detail,
                        $"connections#{group.TargetOf(engines[i].ServerId ?? string.Empty)}"));
                }
            }

            if (configured.Count > 0)
            {
                groups.Add((way, configured));
            }
        }

        _states = states;
        CollectionSync.Sync(
            ConnectionGroups,
            groups,
            group => group.Way.ToString(),
            group => group.Key,
            key => new ConnectionGroupViewModel(Enum.Parse<ConnectionWay>(key)),
            (group, item) =>
            {
                group.Summary = Loc.Format(
                    "Connections_GroupSummary", item.Servers.Count(server => server.Engine.State == EngineConnectionState.Connected), item.Servers.Count);
                CollectionSync.Sync(
                    group.Rows,
                    item.Servers,
                    server => server.Engine.ServerId ?? string.Empty,
                    row => row.Id,
                    id => new ConnectionRowViewModel(id, () => _navigate($"connections#{group.TargetOf(id)}")),
                    (row, server) => row.Set(ServerName(group.Way, server.Engine), string.Empty, server.Card.Text, server.Card.Kind));
            });
        OnPropertyChanged(nameof(HasNoConnections));
        OnPropertyChanged(nameof(ShowsNoConnections));
        Attention.Update(problems);
        StatesChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string ServerName(ConnectionWay way, EngineStatus engine) =>
        engine.ServerName is { Length: > 0 } name ? name
        : Loc.Get(way switch
        {
            ConnectionWay.Mqtt => "Connections_UnnamedMqtt",
            ConnectionWay.Matter => "Matter_Row",
            _ => "Connections_UnnamedHa",
        });

    private void ShowMatter(IReadOnlyList<EngineStatus> matter)
    {
        if (_matter.Count != matter.Count)
        {
            AddCards(_matter, matter, "Connections_GroupMatter", "Connections_GroupMatter", Glyph.PlugConnected, "connections#matter", "connections#matter");
        }
    }

    /// <summary>
    /// Puts up a card for each MQTT server and each Home Assistant, when the servers are not the ones there are
    /// cards for.
    /// </summary>
    private void ShowServers(IReadOnlyList<EngineStatus> mqtt, IReadOnlyList<EngineStatus> homeAssistants)
    {
        var key = string.Join('\n', mqtt.Concat(homeAssistants).Select(server => $"{server.Name}\t{server.ServerId}\t{server.ServerName}"));
        if (key == _servers)
        {
            return;
        }

        _servers = key;
        AddCards(_mqtt, mqtt, "Card_Mqtt", "Card_MqttServer", Glyph.Router, "connections#mqtt=", "connections");
        AddCards(
            _homeAssistant, homeAssistants, "Card_HomeAssistant", "Card_HomeAssistantServer", Glyph.HomeCheckmark, "connections#ha=", "connections#ha");

        Cards.Clear();
        foreach (var card in (IEnumerable<StatusCardViewModel>)[_service, .. _mqtt, .. _homeAssistant, _tray])
        {
            Cards.Add(card);
        }
    }

    private void AddCards(
        List<StatusCardViewModel> cards,
        IReadOnlyList<EngineStatus> servers,
        string titleKey,
        string namedTitleKey,
        Glyph symbol,
        string serverTarget,
        string fallbackTarget)
    {
        cards.Clear();
        foreach (var server in servers)
        {
            // One unnamed server is simply "MQTT", as it always was; several are told apart by their names.
            var name = server.ServerName is { Length: > 0 } serverName ? serverName : server.ServerId;
            var title = servers.Count == 1 && string.IsNullOrEmpty(server.ServerName) || name is null
                ? Loc.Get(titleKey)
                : Loc.Format(namedTitleKey, name);
            var target = server.ServerId is { } id ? serverTarget + id : fallbackTarget;
            cards.Add(new StatusCardViewModel(title, symbol, Loc.Get("Card_OpenConnections"), () => _navigate(target)));
        }
    }

    private static void UpdateEngine(StatusCardViewModel card, EngineStatus? engine)
    {
        if (engine is null || !engine.IsConfigured)
        {
            card.Set(Loc.Get("State_NotConfigured"), StatusKind.Neutral, Loc.Get("State_NotConfiguredDetail"));
            return;
        }

        switch (engine.State)
        {
            case EngineConnectionState.Connected when engine.Issue is { Length: > 0 } issue:
                // Connected, but not doing all it is set up to do.
                card.Set(
                    Loc.Get("State_Connected"), StatusKind.Warning, Loc.TryGet($"Issue_{issue}") ?? Loc.Format("Issue_other", issue));
                break;
            case EngineConnectionState.Connected:
                card.Set(Loc.Get("State_Connected"), StatusKind.Success);
                break;
            case EngineConnectionState.Connecting:
                card.Set(Loc.Get("State_Connecting"), StatusKind.Warning);
                break;
            case EngineConnectionState.Faulted when engine.Issue is { Length: > 0 } issue:
                // Not connected, for a reason that can be named and put right in the settings.
                card.Set(Loc.Get("State_Faulted"), StatusKind.Error, Loc.TryGet($"Issue_{issue}") ?? Loc.Format("Issue_other", issue));
                break;
            case EngineConnectionState.Faulted:
                card.Set(Loc.Get("State_Faulted"), StatusKind.Error, Loc.Get("State_FaultedDetail"));
                break;
            default:
                card.Set(Loc.Get("State_Disconnected"), StatusKind.Warning);
                break;
        }
    }
}

/// <param name="actionText">What clicking the card does, as its tooltip.</param>
/// <param name="open">Opens the page where what the card shows is set up or explained.</param>
public sealed class StatusCardViewModel(string title, Glyph symbol, string actionText, Action open) : ObservableObject
{
    private string _text = string.Empty;
    private string _detail = string.Empty;
    private StatusKind _kind;

    public string Title { get; } = title;

    public Glyph Symbol { get; } = symbol;

    public string ActionText { get; } = actionText;

    public ICommand OpenCommand { get; } = new RelayCommand(open);

    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    public StatusKind Kind
    {
        get => _kind;
        private set => SetProperty(ref _kind, value);
    }

    public void Set(string text, StatusKind kind, string detail = "")
    {
        Text = text;
        Kind = kind;
        Detail = detail;
    }
}

public sealed class EntityRowViewModel(string id) : ObservableObject
{
    private string _name = string.Empty;
    private Glyph _symbol;
    private string _caption = string.Empty;
    private string _valueText = string.Empty;
    private string _sourceText = string.Empty;
    private string _updatedText = string.Empty;
    private bool _isEnabled = true;

    public string Id { get; } = id;

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    public Glyph Symbol
    {
        get => _symbol;
        private set => SetProperty(ref _symbol, value);
    }

    public string Caption
    {
        get => _caption;
        private set => SetProperty(ref _caption, value);
    }

    public string ValueText
    {
        get => _valueText;
        private set => SetProperty(ref _valueText, value);
    }

    public string SourceText
    {
        get => _sourceText;
        private set => SetProperty(ref _sourceText, value);
    }

    public string UpdatedText
    {
        get => _updatedText;
        private set => SetProperty(ref _updatedText, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        private set => SetProperty(ref _isEnabled, value);
    }

    public void Update(EntityStatus status)
    {
        var entity = status.Entity;
        Name = entity.Name;
        Symbol = EntityVisuals.SymbolFor(entity);
        IsEnabled = status.IsEnabled;
        Caption = $"{entity.Id} · {(status.IsEnabled ? EntityVisuals.KindText(entity) : Loc.Get("Entity_Disabled"))}";
        ValueText = status.IsAvailable ? EntityVisuals.FormatState(entity, status.State) : Loc.Get("Entity_Unavailable");
        SourceText = EntityVisuals.FormatSource(status.Source);
        UpdatedText = status.UpdatedAt is { } updated ? updated.ToLocalTime().ToString("T", Loc.Culture) : "—";
    }
}
