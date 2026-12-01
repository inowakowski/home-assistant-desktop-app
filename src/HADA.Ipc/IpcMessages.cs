using System.Text.Json.Serialization;
using HADA.Core.Entities;
using HADA.Core.Models;

namespace HADA.Ipc;

[JsonPolymorphic]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(EntityRegistrationMessage), "entity")]
[JsonDerivedType(typeof(TelemetryMessage), "telemetry")]
[JsonDerivedType(typeof(CommandMessage), "command")]
[JsonDerivedType(typeof(DeviceEventMessage), "deviceEvent")]
[JsonDerivedType(typeof(GetStatusRequest), "getStatus")]
[JsonDerivedType(typeof(StatusResponse), "status")]
[JsonDerivedType(typeof(GetSettingsRequest), "getSettings")]
[JsonDerivedType(typeof(SettingsResponse), "settings")]
[JsonDerivedType(typeof(SaveSettingsRequest), "saveSettings")]
[JsonDerivedType(typeof(SaveUpdateSettingsRequest), "saveUpdateSettings")]
[JsonDerivedType(typeof(TestConnectionRequest), "testConnection")]
[JsonDerivedType(typeof(OperationResponse), "operation")]
[JsonDerivedType(typeof(GetLogsRequest), "getLogs")]
[JsonDerivedType(typeof(LogsResponse), "logs")]
[JsonDerivedType(typeof(CheckForUpdateRequest), "checkForUpdate")]
[JsonDerivedType(typeof(UpdateCheckResponse), "updateCheck")]
[JsonDerivedType(typeof(GetMatterStatusRequest), "getMatterStatus")]
[JsonDerivedType(typeof(MatterStatusResponse), "matterStatus")]
[JsonDerivedType(typeof(MatterActionRequest), "matterAction")]
[JsonDerivedType(typeof(ErrorResponse), "error")]
public abstract record IpcMessage;

/// <summary>First message from a client. The server drops clients speaking another protocol version.</summary>
public sealed record HelloMessage(int ProtocolVersion, string ClientName, IpcClientRole Role = IpcClientRole.Sensors) : IpcMessage;

public sealed record EntityRegistrationMessage(EntityDescriptor Entity) : IpcMessage;

public sealed record TelemetryMessage(TelemetryEvent Reading) : IpcMessage;

/// <summary>
/// From the service to a sensor client: a command for one of the entities that client registered, or one of the
/// <see cref="SessionCommands"/> the service needs done in the user's session.
/// </summary>
public sealed record CommandMessage(ActionCommand Command) : IpcMessage;

/// <summary>From a sensor client to the service: something happened in the user's session, e.g. a quick action was chosen.</summary>
public sealed record DeviceEventMessage(DeviceEvent Event) : IpcMessage;

/// <summary>A request from a control client; the matching response carries the same id.</summary>
public abstract record IpcRequest(Guid RequestId) : IpcMessage;

public abstract record IpcResponse(Guid RequestId) : IpcMessage;

public sealed record GetStatusRequest(Guid RequestId) : IpcRequest(RequestId);

public sealed record StatusResponse(Guid RequestId, ServiceStatus Status) : IpcResponse(RequestId);

public sealed record GetSettingsRequest(Guid RequestId) : IpcRequest(RequestId);

public sealed record SettingsResponse(Guid RequestId, SettingsSnapshot Settings) : IpcResponse(RequestId);

/// <summary>Requires an elevated administrator.</summary>
public sealed record SaveSettingsRequest(Guid RequestId, SettingsUpdate Settings) : IpcRequest(RequestId);

/// <summary>
/// Saves only how the service looks for newer versions. Needs no administrator rights: it decides what the service
/// asks GitHub, never what is downloaded or installed.
/// </summary>
public sealed record SaveUpdateSettingsRequest(Guid RequestId, UpdateSettings Updates) : IpcRequest(RequestId);

/// <summary>Requires an elevated administrator, because the test may send stored secrets to the given address.</summary>
/// <param name="ServerId">Which MQTT server of the settings to test; the first one when <see langword="null"/>.</param>
public sealed record TestConnectionRequest(Guid RequestId, ConnectionTarget Target, SettingsUpdate Settings, string? ServerId = null)
    : IpcRequest(RequestId);

public sealed record OperationResponse(Guid RequestId, OperationResult Result) : IpcResponse(RequestId);

/// <param name="AfterSequence">0 for the most recent entries; otherwise the last sequence number already received.</param>
public sealed record GetLogsRequest(Guid RequestId, long AfterSequence) : IpcRequest(RequestId);

public sealed record LogsResponse(Guid RequestId, IReadOnlyList<LogEntry> Entries) : IpcResponse(RequestId);

/// <summary>Asks the service to look for a newer version now. Needs no administrator rights.</summary>
public sealed record CheckForUpdateRequest(Guid RequestId) : IpcRequest(RequestId);

public sealed record UpdateCheckResponse(Guid RequestId, UpdateCheckResult Result) : IpcResponse(RequestId);

public sealed record GetMatterStatusRequest(Guid RequestId) : IpcRequest(RequestId);

public sealed record MatterStatusResponse(Guid RequestId, MatterStatus Status) : IpcResponse(RequestId);

/// <summary>Requires an elevated administrator: it decides who can control this computer through Matter.</summary>
/// <param name="App">Which app to remove.</param>
public sealed record MatterActionRequest(Guid RequestId, MatterAction Action, int? App = null) : IpcRequest(RequestId);

public enum IpcError
{
    /// <summary>The request needs an elevated administrator.</summary>
    Unauthorized,

    /// <summary>The server has no handler for the request, e.g. the control API is not available.</summary>
    NotSupported,

    Failed,
}

public sealed record ErrorResponse(Guid RequestId, IpcError Error, string Message) : IpcResponse(RequestId);
