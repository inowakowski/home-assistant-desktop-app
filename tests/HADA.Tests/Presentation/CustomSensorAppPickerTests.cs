using HADA.Core;
using HADA.Core.Entities;
using HADA.Core.Input;
using HADA.Ipc;
using HADA.Presentation;
using HADA.Presentation.ViewModels;

namespace HADA.Tests.Presentation;

public sealed class CustomSensorAppPickerTests
{
    [Fact]
    public void Launch_button_quotes_app_path_with_spaces_and_fills_blank_name()
    {
        var desktop = new FakeDesktop(
            installed: [new InstalledApp("Visual Studio Code", @"C:\Program Files\VS Code\Code.exe", "Code")]);
        var sensor = new CustomSensorViewModel(
            new CustomSensorDefinition { Type = CustomSensorType.LaunchButton },
            changed: () => { },
            remove: _ => { },
            desktop);

        Assert.True(sensor.ShowsAppPicker);
        Assert.Single(sensor.AvailableApps);

        sensor.SelectedApp = sensor.AvailableApps[0];

        Assert.Equal("\"C:\\Program Files\\VS Code\\Code.exe\"", sensor.Value);
        Assert.Equal("Visual Studio Code", sensor.Name);
    }

    [Fact]
    public void Process_running_lists_running_apps_before_installed_and_deduplicates()
    {
        var desktop = new FakeDesktop(
            installed:
            [
                new InstalledApp("Spotify", @"C:\Apps\Spotify.exe", "Spotify"),
                new InstalledApp("Discord", @"C:\Apps\Discord.exe", "Discord"),
            ],
            running: [new InstalledApp("Spotify", @"C:\Apps\Spotify.exe", "Spotify", IsRunning: true)]);
        var sensor = new CustomSensorViewModel(
            new CustomSensorDefinition { Type = CustomSensorType.ProcessRunning },
            changed: () => { },
            remove: _ => { },
            desktop);

        Assert.True(sensor.ShowsAppPicker);
        Assert.Equal(2, sensor.AvailableApps.Count);
        Assert.Equal("Spotify", sensor.AvailableApps[0].Value);
        Assert.Equal("Discord", sensor.AvailableApps[1].Value);
    }

    [Fact]
    public void Global_shortcut_normalization_requires_modifier_and_key()
    {
        Assert.True(KeyCombination.TryNormalizeGlobalShortcut("ctrl + alt + h", out var normalized));
        Assert.Equal("Ctrl+Alt+H", normalized);

        Assert.True(KeyCombination.TryNormalizeGlobalShortcut("   ", out var cleared));
        Assert.Equal(string.Empty, cleared);

        Assert.False(KeyCombination.TryNormalizeGlobalShortcut("H", out _));
        Assert.False(KeyCombination.TryNormalizeGlobalShortcut("Ctrl+Alt", out _));
        Assert.False(KeyCombination.TryNormalizeGlobalShortcut("Shift+H", out _));
    }

    [Fact]
    public void Dashboards_list_assigns_per_dashboard_hotkeys()
    {
        var servers = new[]
        {
            new ServerDashboard("home", "Home", "http://home.local:8123/"),
            new ServerDashboard("office", "Office", "http://office.local:8123/"),
        };
        var hotkeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ha:home"] = "Ctrl+Alt+1",
            ["ha:office"] = "Ctrl+Alt+2",
            [Dashboards.OwnId] = "Ctrl+Alt+3",
        };

        var list = Dashboards.List(servers, "http://other.local:8123/", hotkeys);

        Assert.Equal(3, list.Count);
        Assert.Equal("Ctrl+Alt+1", list[0].Hotkey);
        Assert.Equal("Ctrl+Alt+2", list[1].Hotkey);
        Assert.Equal("Ctrl+Alt+3", list[2].Hotkey);
    }

    [Fact]
    public void Relative_notification_url_cannot_escape_base_host()
    {
        var baseUrl = new Uri("http://homeassistant.local:8123/");

        Assert.Equal("http://homeassistant.local:8123/local/door.jpg", NotificationContent.ToHttpUrl("/local/door.jpg", baseUrl));
        Assert.Null(NotificationContent.ToHttpUrl("/http://evil.example/door.jpg", baseUrl));
        Assert.Null(NotificationContent.ToHttpUrl("//evil.example/door.jpg", baseUrl));
        Assert.Null(NotificationContent.ToHttpUrl("/http://[bad", baseUrl));
    }

    private sealed class FakeDesktop(
        IReadOnlyList<InstalledApp>? installed = null,
        IReadOnlyList<InstalledApp>? running = null,
        string? browsedPath = null) : IDesktop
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

        public IReadOnlyList<InstalledApp> InstalledApps() => installed ?? [];

        public IReadOnlyList<InstalledApp> RunningApps() => running ?? [];

        public Task<string?> BrowseProgramAsync() => Task.FromResult(browsedPath);
    }
}
