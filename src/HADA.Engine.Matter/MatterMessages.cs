using System.Text.Json;
using System.Text.Json.Serialization;

namespace HADA.Engine.Matter;

/// <summary>The messages between the engine and the bridge; <c>src/HADA.Matter/PROTOCOL.md</c> describes them.</summary>
internal static class MatterMessages
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T message) => JsonSerializer.Serialize(message, Options);

    /// <summary><see langword="null"/> for what is no message.</summary>
    public static FromBridge? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<FromBridge>(line, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record StartMessage(
    string Name,
    string SerialNumber,
    string UniqueId,
    int Port,
    string? NetworkInterface,
    int Passcode,
    int Discriminator,
    int SoftwareVersion,
    string SoftwareVersionString,
    string? Storage,
    IReadOnlyList<BridgeEntity> Entities)
{
    public string Type { get; } = "start";
}

internal sealed record BridgeEntity(string Id, string Kind, string Name, string UniqueId, BridgeState? State, bool Reachable);

/// <summary>The values that mean something for the kind of device: on or off, a level from 0 to 1, or a measured value.</summary>
internal sealed record BridgeState(bool? On = null, double? Level = null, double? Value = null);

internal sealed record EntityMessage(BridgeEntity Entity)
{
    public string Type { get; } = "entity";
}

internal sealed record RemoveMessage(string Id)
{
    public string Type { get; } = "remove";
}

internal sealed record StateMessage(string Id, BridgeState? State = null, bool? Reachable = null)
{
    public string Type { get; } = "state";
}

internal sealed record PressMessage(string Id)
{
    public string Type { get; } = "press";
}

internal sealed record SimpleMessage(string Type);

internal sealed record RemoveFabricMessage(int Index)
{
    public string Type { get; } = "removeFabric";
}

/// <summary>Whatever the bridge says; which of the values are there depends on <see cref="Type"/>.</summary>
internal sealed record FromBridge
{
    public string Type { get; init; } = string.Empty;

    // ready
    public string? QrCode { get; init; }

    public string? ManualCode { get; init; }

    // status
    public DateTimeOffset? PairingOpenUntil { get; init; }

    public IReadOnlyList<BridgeFabric>? Fabrics { get; init; }

    public IReadOnlyDictionary<string, int?>? Numbers { get; init; }

    // command
    public string? Id { get; init; }

    public bool? On { get; init; }

    public double? Level { get; init; }

    // storage
    public string? Data { get; init; }

    // failed and log
    public string? Code { get; init; }

    public string? Severity { get; init; }

    public string? Text { get; init; }
}

internal sealed record BridgeFabric(int Index, int VendorId, string? Label);
