using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using HADA.Core;
using HADA.Core.Abstractions;
using HADA.Core.Actions;
using HADA.Core.Hosting;
using HADA.Core.Logging;
using HADA.Core.Models;
using HADA.Ipc;
using HADA.Platform.Windows.Desktop;
using HADA.Presentation;
using HADA.Presentation.Localization;
using HADA.Tray.Session;
using HADA.Tray.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HADA.Tray;

/// <summary>
/// Runs in the user's session, in one of two roles chosen by the command line.
/// As the tray it hosts the session sensors (active window, volume, …) and actions (volume, media keys,
/// notifications, …), connects them to the service over the IPC pipe and shows the notification-area icon.
/// As <c>--dashboard</c> it runs the WebView2 dashboard window in its own process. The settings window itself is
/// <c>HADA.App.exe</c>, started as a separate process so the tray stays small in memory.
/// </summary>
/// <remarks>
/// <para>
/// <c>--background</c> starts the tray without opening the window (use it for sign-in startup).
/// <c>--autostart</c> marks a start made by Windows at sign-in; the tray then exits if the user turned autostart off.
/// <c>--settings</c> opens the settings window (<c>HADA.App.exe</c>) and exits.
/// <c>--dashboard</c> runs as the dashboard window, showing the address chosen on the Settings page.
/// <c>--exit</c> tells the tray app that is already running to exit, and its windows to close, and does nothing else.
/// <c>--page overview|connections|entities|custom|settings|logs</c> chooses the page the window opens on.
/// </para>
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "WPF owns the application object; everything is released in OnExit.")]
public partial class App : Application
{
    private const string BackgroundArgument = "--background";
    private const string SettingsArgument = "--settings";
    private const string DashboardArgument = "--dashboard";
    private const string ExitArgument = "--exit";
    private const string PageArgument = "--page";

    // What the dashboard window is known by, a process of its own; a portable copy's suffix is added to it. The
    // main window's names, which the new window shares, are AppInstance.WindowRoleName.
    private const string DashboardRole = @"Local\HADA.Dashboard";

    private Mutex? _singleInstance;
    private AppSignal? _showWindowSignal;
    private AppSignal? _closeWindowSignal;
    private FileLoggerProvider? _fileLog;
    private ILogger _logger = NullLogger.Instance;
    private IHost? _host;
    private TrayIcon? _trayIcon;
    private GlobalHotkeys? _hotkeys;
    private ServiceProcess? _portableService;
    private AppSignal? _exitSignal;
    private AppSignal? _preferencesSignal;
    private QuickActions? _quickActions;
    private IReadOnlyList<QuickActionInfo> _currentQuickActions = [];
    private Window? _roleWindow;
    private bool _isShowingError;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The windows run next to the tray, so each writes its own file.
        var isDashboard = HasArgument(e, DashboardArgument);
        var isWindow = HasArgument(e, SettingsArgument);
        _fileLog = new FileLoggerProvider(new FileLoggerOptions
        {
            FilePath = Path.Combine(
                AppFolders.UserLogs, isDashboard ? "dashboard-window.log" : "tray.log"),
        });
        _logger = _fileLog.CreateLogger(typeof(App).FullName!);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(_logger, args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogBackgroundFailure(_logger, args.Exception);
            args.SetObserved();
        };

        try
        {
            ApplyLanguage();
            var page = GetArgumentValue(e, PageArgument);
            if (isDashboard)
            {
                StartDashboard();
            }
            else if (isWindow)
            {
                OpenWindow(page);
                Shutdown();
            }
            else
            {
                await StartTrayAsync(e, page);
            }
        }
        catch (Exception ex)
        {
            // Without this, a failed start would leave an invisible process behind: no icon, no window, no sensors.
            LogStartFailed(_logger, ex);
            System.Windows.MessageBox.Show(ex.Message, Loc.Get("Error_UnexpectedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWindowSignal?.Dispose();
        _closeWindowSignal?.Dispose();
        _exitSignal?.Dispose();
        _preferencesSignal?.Dispose();
        _hotkeys?.Dispose();
        _trayIcon?.Dispose();
        if (_host is not null)
        {
            _host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            _host.Dispose();
        }

        // After the tray's own sensors, so the service is still there to hear them go.
        _portableService?.Dispose();

        _singleInstance?.Dispose();
        _fileLog?.Dispose();
        base.OnExit(e);
    }

    private async Task StartTrayAsync(StartupEventArgs e, string? page)
    {
        if (HasArgument(e, Autostart.Argument) && !Autostart.IsEnabled)
        {
            // Started by Windows at sign-in, but this user chose not to start HADA with Windows.
            Shutdown();
            return;
        }

        if (HasArgument(e, ExitArgument))
        {
            // Asks the tray app of this copy to exit, e.g. before a portable copy's folders are replaced.
            AppSignal.TrySet(AppInstance.TrayExitSignalName);

            // And its windows, which would keep the program's files in use.
            CloseWindows();
            Shutdown();
            return;
        }

        _singleInstance = new Mutex(initiallyOwned: true, @"Local\HADA.Tray" + AppInstance.Suffix, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // The tray is already running in this session; starting HADA again means "show me the window".
            OpenWindow(page);
            Shutdown();
            return;
        }

        _exitSignal = AppSignal.Listen(AppInstance.TrayExitSignalName, () => Dispatcher.InvokeAsync(() => Shutdown()), once: true);

        if (AppInstance.PortableRoot is { } portableRoot)
        {
            // Nobody installed a service for a portable copy; its tray app runs one for as long as it runs itself.
            _portableService = new ServiceProcess(portableRoot, _logger);
            _portableService.Start();
        }

        // Rooted at the program's own folder: the folder it happens to be started from must not be searched for settings files.
        var builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { Args = e.Args, ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.AddProvider(_fileLog!);

        builder.Services.AddSessionServices();
        _host = builder.Build();

        // Started on the thread pool so hosted services never capture the dispatcher's synchronization context,
        // which would also make the blocking stop in OnExit deadlock.
        await Task.Run(() => _host.StartAsync());

        var ipc = _host.Services.GetRequiredService<IpcClient>();
        _trayIcon = new TrayIcon(
            () => ipc.IsConnected, () => OpenWindow(page: null), OpenDashboard, ExitFromMenu);

        // Notifications: toasts, which can carry a picture and buttons; the icon's plain balloon when a toast fails.
        var bus = _host.Services.GetRequiredService<IEventBus>();
        var toasts = new ToastPresenter(
            (action, origin) => _ = bus.PublishAsync(
                new DeviceEvent { Name = DeviceEvent.NotificationAction, Value = action, Target = origin }).AsTask(),
            (title, message) => Dispatcher.InvokeAsync(() => _trayIcon?.ShowNotification(title, message)),
            _logger);
        try
        {
            toasts.EnsureRegistered();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Tried again with the first notification, which falls back to the icon's balloon if it still fails.
            LogToastRegistrationFailed(_logger, ex.Message);
        }

        _host.Services.GetRequiredService<NotificationPresenter>().Show = request => _ = toasts.ShowAsync(request);

        // Quick actions and personal window/dashboard shortcuts. Hotkeys belong to this, the message-pumping thread.
        _hotkeys = new GlobalHotkeys(_logger);
        _quickActions = _host.Services.GetRequiredService<QuickActions>();
        void ShowQuickActions(IReadOnlyList<QuickActionInfo> actions) => Dispatcher.InvokeAsync(() =>
        {
            _currentQuickActions = actions;
            _trayIcon?.SetQuickActions([.. actions.Select(action => (action.Name, action.Hotkey, (Action)(() => _quickActions.Choose(action))))]);
            RegisterHotkeys();
        });
        _quickActions.Changed += ShowQuickActions;
        ShowQuickActions(_quickActions.Current);

        _preferencesSignal = AppSignal.Listen(
            AppInstance.TrayPreferencesChangedSignalName, () => Dispatcher.InvokeAsync(RegisterHotkeys));

        _host.Services.GetRequiredService<IHostApplicationLifetime>()
            .ApplicationStopping.Register(() => Dispatcher.InvokeAsync(() => Shutdown()));

        if (!HasArgument(e, BackgroundArgument))
        {
            OpenWindow(page);
        }
    }

    /// <summary>
    /// Exit was chosen in the icon's menu. A portable copy's service stops with its tray app, so its windows
    /// have nothing left to show and are closed too; an installed HADA's service runs on, and so may its windows.
    /// </summary>
    private void ExitFromMenu()
    {
        if (AppInstance.IsPortable)
        {
            CloseWindows();
        }

        Shutdown();
    }

    /// <summary>Asks the windows of this copy, the settings window, old or new, and the dashboard, to close.</summary>
    private static void CloseWindows()
    {
        foreach (var role in (string[])[AppInstance.WindowRoleName(elevated: false), AppInstance.WindowRoleName(elevated: true), DashboardRole + AppInstance.Suffix])
        {
            try
            {
                AppSignal.TrySet(role + ".Close");
            }
            catch (UnauthorizedAccessException)
            {
                // The window opened as administrator is not this process's to close.
            }
        }
    }

    /// <summary>
    /// Starts the settings window (<c>HADA.App.exe</c>) as its own process; if one is open already, that process
    /// brings it to the front instead.
    /// </summary>
    private void OpenWindow(string? page)
    {
        string[] pageArguments = page is null ? [] : [PageArgument, page];
        if (FindWindowPath() is { } windowPath)
        {
            Start(windowPath, pageArguments);
        }
        else
        {
            System.Windows.MessageBox.Show(
                $"HADA.App.exe was not found next to {AppContext.BaseDirectory}.",
                Loc.Get("Error_UnexpectedTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    /// <summary>Finds <c>HADA.App.exe</c> beside the tray folder (installed/portable) or in a sibling dev build.</summary>
    private static string? FindWindowPath()
    {
        string[] candidates =
        [
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "app", "HADA.App.exe")),
            Path.Combine(AppContext.BaseDirectory, "HADA.App.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "HADA.App", "bin", "Debug", "net10.0", "HADA.App.exe")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "HADA.App", "bin", "Release", "net10.0", "HADA.App.exe")),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Opens the dashboard window at the dashboard chosen in the menu. The window is another process, and may be
    /// open already: which dashboard is wanted is left where it looks, among the preferences.
    /// </summary>
    private void OpenDashboard(string id)
    {
        UserPreferences.DashboardSelected = id;
        Start(Environment.ProcessPath!, [DashboardArgument]);
    }

    private void RegisterHotkeys()
    {
        if (_hotkeys is null)
        {
            return;
        }

        var entries = new List<(string Shortcut, string Name, Action Pressed)>();
        if (_quickActions is { } quickActions)
        {
            entries.AddRange(_currentQuickActions.Select(action => (action.Hotkey, action.Name, (Action)(() => quickActions.Choose(action)))));
        }

        var openHotkey = UserPreferences.OpenWindowHotkey;
        if (openHotkey.Length > 0)
        {
            entries.Add((openHotkey, Loc.Get("Tray_Open"), () => OpenWindow(page: null)));
        }

        var dashboards = UserPreferences.AllDashboards;
        foreach (var dashboard in dashboards)
        {
            if (dashboard.Hotkey.Length > 0)
            {
                var id = dashboard.Id;
                var label = dashboards.Count == 1 ? Loc.Get("Tray_Dashboard") : Loc.Format("Tray_DashboardNamed", dashboard.Name);
                entries.Add((dashboard.Hotkey, label, () => OpenDashboard(id)));
            }
        }

        _hotkeys.Set(entries);
    }

    /// <summary>Starts a window: this program again in another of its roles, or the new window.</summary>
    private void Start(string program, string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            LogWindowStartFailed(_logger, ex);
            System.Windows.MessageBox.Show(ex.Message, Loc.Get("Error_UnexpectedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>The dashboard window: one per user; asked for again, the one that is open comes to the front.</summary>
    private void StartDashboard()
    {
        if (UserPreferences.SelectedDashboard is not { } dashboard || !TakeWindowRole(DashboardRole + AppInstance.Suffix))
        {
            Shutdown();
            return;
        }

        var window = new DashboardWindow(dashboard.Address, DashboardName(dashboard));
        _roleWindow = window;
        window.Closed += (_, _) => Shutdown();
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// Makes this process the one showing a kind of window. Returns <see langword="false"/> when another process
    /// already is; that one is then asked to bring its window to the front.
    /// </summary>
    private bool TakeWindowRole(string name)
    {
        _singleInstance = new Mutex(initiallyOwned: true, name, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // This process was started by the user and may take the foreground; pass that right on.
            Shell.LetAnotherComeToFront();
            AppSignal.TrySet(name + ".Show");

            return false;
        }

        _showWindowSignal = AppSignal.Listen(name + ".Show", () => Dispatcher.InvokeAsync(BringWindowToFront));

        // Shutdown and not Close: whoever asks is about to replace or remove the program, and cannot wait for an answer.
        _closeWindowSignal = AppSignal.Listen(name + ".Close", () => Dispatcher.InvokeAsync(() => Shutdown()), once: true);
        return true;
    }

    /// <summary>The name a dashboard goes by where there are several; none where it is the only one.</summary>
    private static string? DashboardName(Dashboard dashboard) => UserPreferences.AllDashboards.Count > 1 ? dashboard.Name : null;

    private void BringWindowToFront()
    {
        if (_roleWindow is null)
        {
            return;
        }

        // Asked for again from the menu, perhaps for another Home Assistant than the one it shows.
        if (_roleWindow is DashboardWindow dashboardWindow && UserPreferences.SelectedDashboard is { } selected)
        {
            dashboardWindow.ShowDashboard(selected.Address, DashboardName(selected));
        }

        if (_roleWindow.WindowState == WindowState.Minimized)
        {
            _roleWindow.WindowState = WindowState.Normal;
        }

        _roleWindow.Activate();
    }

    private static bool HasArgument(StartupEventArgs e, string argument) =>
        e.Args.Contains(argument, StringComparer.OrdinalIgnoreCase);

    private static string? GetArgumentValue(StartupEventArgs e, string argument)
    {
        var index = Array.FindIndex(e.Args, candidate => string.Equals(candidate, argument, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < e.Args.Length ? e.Args[index + 1] : null;
    }

    private static void ApplyLanguage()
    {
        CultureInfo.DefaultThreadCurrentUICulture = Loc.Culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(Loc.Culture.IetfLanguageTag)));
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the tray and its sensors alive; report the problem instead of crashing.
        e.Handled = true;
        LogUnhandled(_logger, e.Exception);

        // One box at a time: a message box pumps messages, so a fault that repeats would otherwise stack boxes
        // on top of each other until the process runs out of stack.
        if (_isShowingError)
        {
            return;
        }

        _isShowingError = true;
        try
        {
            System.Windows.MessageBox.Show(e.Exception.Message, Loc.Get("Error_UnexpectedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isShowingError = false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notifications could not be registered with Windows: {Reason}")]
    private static partial void LogToastRegistrationFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "HADA could not start.")]
    private static partial void LogStartFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The HADA window could not be opened.")]
    private static partial void LogWindowStartFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled error in the user interface.")]
    private static partial void LogUnhandled(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A background task failed without being observed.")]
    private static partial void LogBackgroundFailure(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "HADA is crashing.")]
    private static partial void LogCrash(ILogger logger, Exception? exception);
}
