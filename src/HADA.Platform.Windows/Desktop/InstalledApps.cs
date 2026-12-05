using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using HADA.Core;
using Microsoft.Win32;

namespace HADA.Platform.Windows.Desktop;

/// <summary>
/// Discovers installed desktop applications (Start Menu shortcuts, App Paths, Uninstall entries) and currently
/// running windowed processes so users can pick them in Custom Entities instead of typing paths or process names.
/// </summary>
public static class InstalledApps
{
    private const string AppPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly string[] IgnoredNamePrefixes =
    [
        "Uninstall", "Odinstaluj", "Remove ", "Repair ", "Modify ", "Help", "Pomoc", "ReadMe", "README", "License",
    ];

    private static readonly HashSet<string> IgnoredExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "uninstall.exe", "uninst.exe", "unins000.exe", "unins001.exe", "setup.exe", "msiexec.exe",
        "cmd.exe", "conhost.exe", "rundll32.exe", "regsvr32.exe", "werfault.exe", "explorer.exe",
    };

    /// <summary>Installed desktop applications sorted by display name, deduplicated by executable path.</summary>
    public static IReadOnlyList<InstalledApp> Installed()
    {
        var byPath = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

        ReadStartMenu(byPath);
        ReadUninstallEntries(byPath);
        ReadAppPaths(byPath);

        return [.. byPath.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Applications that currently have a visible window, sorted by name and deduplicated by process name.</summary>
    public static IReadOnlyList<InstalledApp> Running()
    {
        var byProcess = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return [];
        }

        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    if (process.MainWindowHandle == 0 || string.IsNullOrWhiteSpace(process.ProcessName))
                    {
                        continue;
                    }

                    var processName = process.ProcessName;
                    if (byProcess.ContainsKey(processName))
                    {
                        continue;
                    }

                    var path = string.Empty;
                    var displayName = processName;
                    try
                    {
                        if (process.MainModule?.FileName is { Length: > 0 } fileName)
                        {
                            path = fileName;
                            var description = process.MainModule.FileVersionInfo.FileDescription?.Trim();
                            if (!string.IsNullOrWhiteSpace(description))
                            {
                                displayName = description;
                            }
                        }
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        // Elevated or protected processes cannot be inspected for their module path; process name is enough.
                    }

                    byProcess[processName] = new InstalledApp(displayName, path, processName, IsRunning: true);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                }
            }
        }

        return [.. byProcess.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Resolves a Windows <c>.lnk</c> shortcut to its target file path, or <see langword="null"/> if it cannot be resolved.</summary>
    public static string? ResolveShortcut(string shortcutPath)
    {
        object? shellLink = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ShellLinkClsid);
            if (type is null)
            {
                return null;
            }

            shellLink = Activator.CreateInstance(type);
            if (shellLink is not IShellLinkW link || shellLink is not IPersistFile file)
            {
                return null;
            }

            file.Load(shortcutPath, mode: 0);
            var buffer = new char[1024];
            link.GetPath(buffer, buffer.Length, IntPtr.Zero, flags: 0);
            var end = Array.IndexOf(buffer, '\0');
            var target = end >= 0 ? new string(buffer, 0, end) : new string(buffer);
            target = Environment.ExpandEnvironmentVariables(target.Trim());
            return target.Length > 0 ? target : null;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (shellLink is not null && Marshal.IsComObject(shellLink))
            {
                Marshal.ReleaseComObject(shellLink);
            }
        }
    }

    private static void ReadStartMenu(Dictionary<string, InstalledApp> byPath)
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        ];

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 4,
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var shortcut in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    var name = Path.GetFileNameWithoutExtension(shortcut).Trim();
                    if (string.IsNullOrWhiteSpace(name) || IsIgnoredName(name))
                    {
                        continue;
                    }

                    if (ResolveShortcut(shortcut) is { } target)
                    {
                        TryAdd(byPath, name, target);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
            }
        }
    }

    private static void ReadUninstallEntries(Dictionary<string, InstalledApp> byPath)
    {
        foreach (var hive in (RegistryHive[])[RegistryHive.CurrentUser, RegistryHive.LocalMachine])
        {
            foreach (var view in (RegistryView[])[RegistryView.Registry64, RegistryView.Registry32])
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = root.OpenSubKey(UninstallKey);
                    foreach (var subName in uninstall?.GetSubKeyNames() ?? [])
                    {
                        try
                        {
                            using var entry = uninstall!.OpenSubKey(subName);
                            if (entry is null || entry.GetValue("SystemComponent") is int sc && sc == 1)
                            {
                                continue;
                            }

                            var name = (entry.GetValue("DisplayName") as string)?.Trim();
                            if (string.IsNullOrWhiteSpace(name) || IsIgnoredName(name))
                            {
                                continue;
                            }

                            if (ExtractExePath(entry.GetValue("DisplayIcon") as string) is { } iconExe)
                            {
                                TryAdd(byPath, name, iconExe);
                            }
                        }
                        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                        {
                        }
                    }
                }
                catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                {
                }
            }
        }
    }

    private static void ReadAppPaths(Dictionary<string, InstalledApp> byPath)
    {
        foreach (var hive in (RegistryHive[])[RegistryHive.CurrentUser, RegistryHive.LocalMachine])
        {
            foreach (var view in (RegistryView[])[RegistryView.Registry64, RegistryView.Registry32])
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var appPaths = root.OpenSubKey(AppPathsKey);
                    foreach (var subName in appPaths?.GetSubKeyNames() ?? [])
                    {
                        try
                        {
                            using var entry = appPaths!.OpenSubKey(subName);
                            if (ExtractExePath(entry?.GetValue(null) as string) is not { } exePath)
                            {
                                continue;
                            }

                            var fallbackName = Path.GetFileNameWithoutExtension(exePath);
                            TryAdd(byPath, fallbackName, exePath);
                        }
                        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                        {
                        }
                    }
                }
                catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                {
                }
            }
        }
    }

    private static void TryAdd(Dictionary<string, InstalledApp> byPath, string name, string exePath)
    {
        if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var fileName = Path.GetFileName(exePath);
        if (string.IsNullOrEmpty(fileName) || IgnoredExecutables.Contains(fileName) || !File.Exists(exePath))
        {
            return;
        }

        var processName = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(processName))
        {
            return;
        }

        byPath.TryAdd(exePath, new InstalledApp(name, exePath, processName));
    }

    private static bool IsIgnoredName(string name) =>
        IgnoredNamePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static string? ExtractExePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = Environment.ExpandEnvironmentVariables(raw.Trim());
        if (value.StartsWith('"'))
        {
            var end = value.IndexOf('"', 1);
            if (end > 1)
            {
                value = value[1..end];
            }
        }
        else
        {
            // DisplayIcon often ends with ",0" or ",-101".
            var comma = value.LastIndexOf(',');
            if (comma > 0)
            {
                value = value[..comma].Trim();
            }
        }

        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value : null;
    }

    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] file, int maxPath, IntPtr findData, uint flags);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);

        [PreserveSig]
        int IsDirty();

        void Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);
    }
}
