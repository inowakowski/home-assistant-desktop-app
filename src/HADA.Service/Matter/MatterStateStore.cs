using System.Text.Json;
using HADA.Engine.Matter;
using HADA.Service.Settings;

namespace HADA.Service.Matter;

/// <summary>
/// Keeps what Matter has to remember in <c>matter.json</c> beside the settings, encrypted as a whole like the other
/// secrets: whoever had it could pass for this computer. A file of its own, since saving the settings file makes the
/// engines restart.
/// </summary>
public sealed partial class MatterStateStore(SettingsStore settings, ILogger<MatterStateStore> logger) : IMatterStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Lock _lock = new();

    public string FilePath => Path.Combine(settings.FolderPath, "matter.json");

    /// <summary><see langword="null"/> when the file is missing, unreadable, damaged or from another computer.</summary>
    public MatterState? Load()
    {
        lock (_lock)
        {
            try
            {
                var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllBytes(FilePath), JsonOptions);
                return SettingsStore.TryUnprotect(stored?.Secret) is { Length: > 0 } text
                    ? JsonSerializer.Deserialize<MatterState>(text, JsonOptions)
                    : null;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is JsonException or UnauthorizedAccessException or IOException)
            {
                LogLoadFailed(logger, FilePath, ex.Message);
                return null;
            }
        }
    }

    public void Save(MatterState? state)
    {
        lock (_lock)
        {
            try
            {
                if (state is null)
                {
                    File.Delete(FilePath);
                    return;
                }

                if (!settings.TryEnsureFolder())
                {
                    LogSaveFailed(logger, FilePath, "the folder cannot be created");
                    return;
                }

                // Write-then-rename, as for the settings file.
                var stored = new Stored(SettingsStore.Protect(JsonSerializer.Serialize(state, JsonOptions)));
                var temporaryPath = FilePath + ".tmp";
                File.WriteAllBytes(temporaryPath, JsonSerializer.SerializeToUtf8Bytes(stored, JsonOptions));
                File.Move(temporaryPath, FilePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogSaveFailed(logger, FilePath, ex.Message);
            }
        }
    }

    /// <param name="Secret">The state as JSON, encrypted as <see cref="SettingsStore.Protect"/> does it; base64-encoded.</param>
    private sealed record Stored(string Secret);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} could not be read ({Reason}); the computer has to be added to the apps that use Matter again.")]
    private static partial void LogLoadFailed(ILogger logger, string path, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "What Matter has to remember could not be saved to {Path} ({Reason}); the computer may have to be added to the apps that use it again.")]
    private static partial void LogSaveFailed(ILogger logger, string path, string reason);
}
