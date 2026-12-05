namespace HADA.Core;

/// <param name="Name">Display name shown to the user, e.g. "Visual Studio Code".</param>
/// <param name="Path">Full path to the executable, or empty when only a running process name is known.</param>
/// <param name="ProcessName">Process name without the file extension, e.g. "Code".</param>
/// <param name="IsRunning">Whether the application is currently running.</param>
public sealed record InstalledApp(string Name, string Path, string ProcessName, bool IsRunning = false);
