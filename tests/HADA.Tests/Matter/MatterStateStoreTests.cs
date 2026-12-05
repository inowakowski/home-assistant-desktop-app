using HADA.Engine.Matter;
using HADA.Core.Entities;
using HADA.Ipc;
using HADA.Service;
using HADA.Service.Matter;
using HADA.Service.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HADA.Tests.Matter;

public sealed class MatterStateStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hada-matter-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly MatterStateStore _store;

    public MatterStateStoreTests() =>
        _store = new MatterStateStore(new SettingsStore(_folder, protectFolder: false), NullLogger<MatterStateStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void What_is_saved_is_loaded_again_and_unreadable_in_the_file()
    {
        var state = MatterState.Create() with
        {
            Storage = "{\"keys\":\"of the apps\"}",
            Devices = new Dictionary<string, MatterKnownDevice> { ["audio_mute"] = new("desk Mute", MatterKind.Outlet, DateTimeOffset.UnixEpoch) },
        };

        _store.Save(state);
        var loaded = _store.Load()!;

        Assert.Equal(state.Passcode, loaded.Passcode);
        Assert.Equal(state.UniqueId, loaded.UniqueId);
        Assert.Equal(state.Storage, loaded.Storage);
        Assert.Equal(state.Devices["audio_mute"], loaded.Devices["audio_mute"]);
        var file = File.ReadAllText(_store.FilePath);
        Assert.DoesNotContain("of the apps", file, StringComparison.Ordinal);
        Assert.DoesNotContain(state.SerialNumber, file, StringComparison.Ordinal);
        Assert.DoesNotContain("audio_mute", file, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"secret\":\"bm90IGVuY3J5cHRlZA==\"}")]
    public void A_missing_or_damaged_file_is_no_state(string? content)
    {
        if (content is not null)
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(_store.FilePath, content);
        }

        Assert.Null(_store.Load());
    }

    [Fact]
    public void What_is_forgotten_is_gone()
    {
        _store.Save(MatterState.Create());
        _store.Save(null);

        Assert.Null(_store.Load());
        Assert.False(File.Exists(_store.FilePath));
    }

    [Fact]
    public void Saved_settings_reach_the_engine()
    {
        var saved = new MatterSettings(Enabled: true, DeviceName: "desk", Port: 5541, NetworkInterface: "Wi-Fi")
        {
            Sharing = new MatterSharing
            {
                Controls = false,
                Sensors = false,
                Buttons = false,
                PowerButtons = true,
                QuickActions = false,
                Volume = MatterVolume.Dimmer,
                ExcludedEntities = ["audio_mute", "lock_screen"],
            },
        };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(StoredSettingsConfigurationProvider.ToConfiguration(new StoredSettings { Matter = saved }))
            .Build();

        var options = configuration.GetSection(MatterOptions.SectionName).Get<MatterOptions>()!;

        Assert.True(options.Enabled);
        Assert.Equal(("desk", 5541, "Wi-Fi"), (options.DeviceName, options.Port, options.NetworkInterface));
        Assert.Equal(saved.Sharing, options.ToSharing());
    }

    [Theory]
    [InlineData("desk", 5540, true)]
    [InlineData("", 1024, true)]
    [InlineData("Biuro żółć", 5540, true)]
    [InlineData("desk", 80, false)]
    [InlineData("desk", 65536, false)]
    [InlineData("a name that is longer than Matter lets any device be called", 5540, false)]
    [InlineData("Żółć gęślą jaźń komputer biuro", 5540, false)]
    [InlineData("two\nlines", 5540, false)]
    public void The_service_checks_the_settings_itself(string name, int port, bool valid)
    {
        var update = new SettingsUpdate([], [], [], [], [], new MatterSettings(true, name, port));

        Assert.Equal(valid, ServiceControl.Validate(update) is null);
    }

    [Fact]
    public void The_service_limits_excluded_matter_entities()
    {
        var ok = new SettingsUpdate([], [], [], [], [], new MatterSettings(true, "desk", 5540)
        {
            Sharing = new MatterSharing { ExcludedEntities = ["audio_mute", "lock_screen"] },
        });
        var tooMany = new SettingsUpdate([], [], [], [], [], new MatterSettings(true, "desk", 5540)
        {
            Sharing = new MatterSharing { ExcludedEntities = [.. Enumerable.Range(0, 257).Select(i => $"entity_{i}")] },
        });

        Assert.Null(ServiceControl.Validate(ok));
        Assert.NotNull(ServiceControl.Validate(tooMany));
    }

    [Fact]
    public void The_bridge_is_told_nothing_of_the_services_environment()
    {
        Environment.SetEnvironmentVariable("NODE_OPTIONS", "--require evil.js");
        try
        {
            Assert.DoesNotContain("NODE_OPTIONS", MatterBridgeFiles.Environment.Keys, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("PATH", MatterBridgeFiles.Environment.Keys, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("NODE_OPTIONS", null);
        }
    }

    [Fact]
    public void The_bridge_may_read_its_own_folder_and_nothing_else()
    {
        var files = MatterBridgeFiles.Beside(Path.Combine(_folder, "service"));

        Assert.Equal(Path.Combine(_folder, "matter"), Path.GetDirectoryName(files.Script));
        Assert.Contains("--permission", files.Arguments);
        Assert.Contains($"--allow-fs-read={Path.Combine(_folder, "matter", "*")}", files.Arguments);
        Assert.DoesNotContain(files.Arguments, argument => argument.StartsWith("--allow", StringComparison.Ordinal) && !argument.StartsWith("--allow-fs-read=", StringComparison.Ordinal));
        Assert.False(files.Exist);
    }
}
