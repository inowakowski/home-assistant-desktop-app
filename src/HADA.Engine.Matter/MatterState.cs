using System.Security.Cryptography;
using HADA.Core.Entities;

namespace HADA.Engine.Matter;

/// <summary>
/// What has to stay the same between runs for the apps to know the computer again: its codes, the keys of the apps
/// it was added to, and the devices they have seen. A secret as a whole.
/// </summary>
public sealed record MatterState
{
    /// <summary>The number in the pairing codes: whoever knows it can add the computer to an app while that is allowed.</summary>
    public int Passcode { get; init; }

    /// <summary>Tells devices that are being added at the same time apart.</summary>
    public int Discriminator { get; init; }

    public string SerialNumber { get; init; } = string.Empty;

    public string UniqueId { get; init; } = string.Empty;

    /// <summary>What the bridge has to remember, as it gave it.</summary>
    public string? Storage { get; init; }

    /// <summary>The devices shared last time, by entity id.</summary>
    public IReadOnlyDictionary<string, MatterKnownDevice> Devices { get; init; } = new Dictionary<string, MatterKnownDevice>();

    public static MatterState Create() => new()
    {
        Passcode = NewPasscode(),
        Discriminator = RandomNumberGenerator.GetInt32(0, 0x1000),
        SerialNumber = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
        UniqueId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
    };

    /// <summary>Any number of eight digits but those the Matter specification rules out, as too easily guessed.</summary>
    public static int NewPasscode()
    {
        while (true)
        {
            var passcode = RandomNumberGenerator.GetInt32(1, 99999999);
            if (IsAllowed(passcode))
            {
                return passcode;
            }
        }
    }

    public static bool IsAllowed(int passcode) =>
        passcode is > 0 and < 99999999 and not 12345678 and not 87654321 && passcode % 11111111 != 0;

    // Never let the codes and keys end up in logs through the record's generated ToString.
    public override string ToString() => $"MatterState {{ Devices = {Devices.Count} }}";
}

/// <summary>
/// A device as it was last shared. Its source may not be there yet when the bridge starts, as a tray entity's
/// before anyone signed in: an app that finds a device gone forgets its name and room, so it is kept, unreachable.
/// </summary>
/// <param name="SeenAt">When its entity was last there; one that has not been for long is dropped.</param>
public sealed record MatterKnownDevice(string Name, MatterKind Kind, DateTimeOffset SeenAt);

/// <summary>Keeps the state between runs. Not part of the settings: it is the engine that writes this.</summary>
public interface IMatterStateStore
{
    /// <summary><see langword="null"/> when there is none, or it cannot be read here.</summary>
    MatterState? Load();

    /// <param name="state"><see langword="null"/> to forget it.</param>
    void Save(MatterState? state);
}

/// <summary>Remembers the state for as long as the process runs; for tests and for hosts without a folder to write to.</summary>
public sealed class InMemoryMatterStateStore : IMatterStateStore
{
    private volatile MatterState? _state;

    public MatterState? Load() => _state;

    public void Save(MatterState? state) => _state = state;
}
