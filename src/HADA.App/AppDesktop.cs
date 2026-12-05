using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using HADA.Core;
using HADA.Platform.Linux;
using HADA.Platform.MacOS;
using HADA.Platform.Windows.Desktop;
using HADA.Platform.Windows.Network;
using HADA.Platform.Windows.Sensors;
using HADA.Presentation;
using HADA.Presentation.Localization;
using HADA.Presentation.ViewModels;

namespace HADA.App;

/// <summary>
/// What the window's view models get from the system and from Avalonia. Windows has all of it; on other systems
/// what HADA cannot do there yet answers as if there were nothing.
/// </summary>
internal sealed class AppDesktop(TopLevel window) : IDesktop
{
    private static readonly TimeSpan InstalledAppsCacheTtl = TimeSpan.FromSeconds(10);
    private (DateTime At, IReadOnlyList<InstalledApp> Apps)? _installedAppsCache;

    public bool StartsWithSystem
    {
        get => OperatingSystem.IsWindows() ? Autostart.IsEnabled
            : OperatingSystem.IsLinux() ? LinuxAutostart.IsEnabled
            : OperatingSystem.IsMacOS() && MacAutostart.IsEnabled;
        set
        {
            if (OperatingSystem.IsWindows())
            {
                Autostart.IsEnabled = value;
            }
            else if (OperatingSystem.IsLinux())
            {
                LinuxAutostart.IsEnabled = value;
            }
            else if (OperatingSystem.IsMacOS())
            {
                MacAutostart.IsEnabled = value;
            }
        }
    }

    /// <summary>Elsewhere there is no administrator window: the window is the user's.</summary>
    public bool RunsAsSessionUser => !OperatingSystem.IsWindows() || Elevation.RunsAsSessionUser();

    public void CopyText(string text) => _ = window.Clipboard?.SetTextAsync(text);

    public void OpenInBrowser(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (OperatingSystem.IsWindows())
        {
            Shell.OpenInBrowser(address);
        }
        else if (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
        {
            using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
        }
    }

    public void StartInstaller(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    public IReadOnlyList<InstalledBrowser> InstalledBrowsers() => OperatingSystem.IsWindows() ? Browsers.Installed() : [];

    public IReadOnlyList<UsbDeviceOption> ConnectedUsbDevices() =>
        OperatingSystem.IsWindows() ? ConnectedWindowsDevices()
        : OperatingSystem.IsLinux() ? [.. new LinuxUsbDevices().ConnectedModels().Select(device => new UsbDeviceOption(device.MatchId, device.Name))]
        : OperatingSystem.IsMacOS() ? [.. new MacUsbDevices().ConnectedModels().Select(device => new UsbDeviceOption(device.MatchId, device.Name))]
        : [];

    public IReadOnlyList<string> ConnectedNetworks() =>
        OperatingSystem.IsWindows() ? WindowsNetworkLocation.Read()
        : OperatingSystem.IsLinux() ? LinuxNetworkLocation.Read()
        : OperatingSystem.IsMacOS() ? MacNetworkLocation.Read()
        : [];

    public IReadOnlyList<InstalledApp> InstalledApps()
    {
        if (_installedAppsCache is { } cached && DateTime.UtcNow - cached.At < InstalledAppsCacheTtl)
        {
            return cached.Apps;
        }

        IReadOnlyList<InstalledApp> apps =
            OperatingSystem.IsWindows() ? InstalledWindowsApps()
            : OperatingSystem.IsLinux() ? InstalledLinuxApps()
            : OperatingSystem.IsMacOS() ? InstalledMacApps()
            : [];
        _installedAppsCache = (DateTime.UtcNow, apps);
        return apps;
    }

    public IReadOnlyList<InstalledApp> RunningApps() =>
        OperatingSystem.IsWindows() ? RunningWindowsApps()
        : RunningUnixApps();

    public async Task<string?> BrowseProgramAsync()
    {
        if (window.StorageProvider is not { CanOpen: true } storage)
        {
            return null;
        }

        IReadOnlyList<FilePickerFileType> filters = OperatingSystem.IsWindows()
            ? [new FilePickerFileType("Programs") { Patterns = ["*.exe", "*.lnk", "*.bat", "*.cmd"] }, FilePickerFileTypes.All]
            : OperatingSystem.IsMacOS()
            ? [new FilePickerFileType("Applications") { Patterns = ["*.app"] }, FilePickerFileTypes.All]
            : [FilePickerFileTypes.All];

        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Get("Custom_BrowseApp"),
            AllowMultiple = false,
            FileTypeFilter = filters,
        });

        var path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (OperatingSystem.IsWindows() && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveWindowsShortcut(path) ?? path;
        }

        return path;
    }

    [SupportedOSPlatform("windows")]
    private static UsbDeviceOption[] ConnectedWindowsDevices() =>
        [.. PnpDevices.ConnectedUsbDevices().Select(device => new UsbDeviceOption(device.MatchId, device.Name))];

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<InstalledApp> InstalledWindowsApps() =>
        HADA.Platform.Windows.Desktop.InstalledApps.Installed();

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<InstalledApp> RunningWindowsApps() =>
        HADA.Platform.Windows.Desktop.InstalledApps.Running();

    [SupportedOSPlatform("windows")]
    private static string? ResolveWindowsShortcut(string path) =>
        HADA.Platform.Windows.Desktop.InstalledApps.ResolveShortcut(path);

    private static IReadOnlyList<InstalledApp> InstalledLinuxApps()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] folders = ["/usr/share/applications", Path.Combine(home, ".local", "share", "applications")];
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.desktop"))
                {
                    if (ParseDesktopEntry(file) is { } app)
                    {
                        apps.TryAdd(app.Path, app);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return [.. apps.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static InstalledApp? ParseDesktopEntry(string file)
    {
        try
        {
            string? name = null;
            string? exec = null;
            var inDesktopEntry = false;
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith('['))
                {
                    inDesktopEntry = line.Equals("[Desktop Entry]", StringComparison.Ordinal);
                    continue;
                }

                if (!inDesktopEntry)
                {
                    continue;
                }

                if (line.Equals("NoDisplay=true", StringComparison.OrdinalIgnoreCase)
                    || line.Equals("Hidden=true", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                if (name is null && line.StartsWith("Name=", StringComparison.Ordinal))
                {
                    name = line["Name=".Length..].Trim();
                }
                else if (exec is null && line.StartsWith("Exec=", StringComparison.Ordinal))
                {
                    exec = line["Exec=".Length..].Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exec))
            {
                return null;
            }

            // Take the executable token from Exec= (strip desktop field codes like %u/%F).
            var command = exec.StartsWith('"') && exec.IndexOf('"', 1) is > 1 and var end
                ? exec[1..end]
                : exec.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            var processName = Path.GetFileNameWithoutExtension(command);
            return string.IsNullOrWhiteSpace(processName) ? null : new InstalledApp(name, command, processName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IReadOnlyList<InstalledApp> InstalledMacApps()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] folders = ["/Applications", Path.Combine(home, "Applications")];
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                foreach (var bundle in Directory.EnumerateDirectories(folder, "*.app"))
                {
                    var name = Path.GetFileNameWithoutExtension(bundle);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        apps.TryAdd(bundle, new InstalledApp(name, bundle, name));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return [.. apps.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static IReadOnlyList<InstalledApp> RunningUnixApps()
    {
        var byName = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(process.ProcessName))
                        {
                            byName.TryAdd(process.ProcessName, new InstalledApp(process.ProcessName, string.Empty, process.ProcessName, IsRunning: true));
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return [];
        }

        return [.. byName.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
