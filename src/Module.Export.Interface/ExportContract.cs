using System.Text.Json.Serialization;

namespace VeloTime.Module.Export.Interface;

/// <summary>Services a rider can send sessions to (docs/session-export-plan.md). Codes travel as lower case.</summary>
public static class ExportProviders
{
    public const string Strava = "strava";

    public static readonly IReadOnlyList<string> All = [Strava];
}

/// <summary>The state of a rider's connection to an export service.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExportConnectionStatus>))]
public enum ExportConnectionStatus
{
    /// <summary>Not connected, or disconnected.</summary>
    [JsonStringEnumMemberName("not_connected")] NotConnected,
    /// <summary>Connected with the upload scope; tokens refresh on use.</summary>
    [JsonStringEnumMemberName("connected")] Connected,
    /// <summary>The service refused the stored grant (revoked or expired); the rider must connect again.</summary>
    [JsonStringEnumMemberName("reconnect_needed")] ReconnectNeeded,
}

/// <summary>Where one export of a session to a service stands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExportJobStatus>))]
public enum ExportJobStatus
{
    /// <summary>Waiting for the upload worker (also while rate limited).</summary>
    [JsonStringEnumMemberName("queued")] Queued,
    /// <summary>Uploaded; the service is still processing the file.</summary>
    [JsonStringEnumMemberName("processing")] Processing,
    /// <summary>The activity exists on the service (<see cref="ExportJobDTO.RemoteUrl"/>).</summary>
    [JsonStringEnumMemberName("done")] Done,
    /// <summary>The service already had this activity (<see cref="ExportJobDTO.RemoteUrl"/> when it said which).</summary>
    [JsonStringEnumMemberName("duplicate")] Duplicate,
    /// <summary>The upload failed for good (<see cref="ExportJobDTO.Error"/>); the rider may send again.</summary>
    [JsonStringEnumMemberName("failed")] Failed,
    /// <summary>The rider deleted the activity on the service (its delete event, or the rider's word when sending
    /// again); the rider may send again.</summary>
    [JsonStringEnumMemberName("deleted")] Deleted,
}

/// <summary>A rider's connection to one service.</summary>
/// <param name="Provider">The service code, for example <c>strava</c>.</param>
/// <param name="Status">Connection state.</param>
/// <param name="ConnectedAt">When the rider connected, UTC.</param>
/// <param name="RemoteAccountId">The rider's account id on the service (Strava athlete id).</param>
public sealed record ExportConnectionDTO(string Provider, ExportConnectionStatus Status, DateTimeOffset? ConnectedAt, string? RemoteAccountId);

/// <summary>Starts connecting a service. <paramref name="ReturnPath"/> is a local path the browser returns to.</summary>
public sealed record StartExportConnectionRequest(string? ReturnPath);

/// <summary>The service's consent page to send the browser to.</summary>
public sealed record ExportAuthorizeDTO(string AuthorizeUrl);

/// <summary>The query values the service's consent page redirected back with.</summary>
public sealed record CompleteExportConnectionRequest(string? Code, string? State, string? Scope, string? Error);

/// <summary>The result of a completed connection: the local path to return to.</summary>
public sealed record ExportConnectionCompletedDTO(ExportConnectionDTO Connection, string ReturnPath);

/// <summary>
/// Sends one session to a service. The caller builds the file from the rider's own session (the WebUI BFF reads it
/// from Statistics with the rider's token); Export only sends it to the rider's own connected account.
/// </summary>
/// <param name="Provider">The service code.</param>
/// <param name="Format">The file format: <c>fit</c>.</param>
/// <param name="File">The activity file.</param>
/// <param name="Name">Activity title, at most 255 characters.</param>
/// <param name="Description">Activity description, at most 2000 characters.</param>
/// <param name="ContentHash">A hash of the session data the file was built from (for re-export after a recompute).</param>
/// <param name="HasPositions">The file places the session on the map (the layout has an outline). Strava then gets it
/// as an outdoor-style activity with a map instead of a trainer ride (docs/track-map-plan.md "Export with positions").</param>
/// <param name="Again">Send again although an earlier export is done: the rider deleted the activity on the service
/// and its delete event never reached VeloTime. The earlier export becomes <see cref="ExportJobStatus.Deleted"/>, on
/// the rider's word; one
/// still queued or processing is never replaced. When the activity is still there the service usually reports a
/// duplicate.</param>
public sealed record QueueSessionExportRequest(string Provider, string Format, byte[] File, string Name, string? Description, string ContentHash,
    bool HasPositions = false, bool Again = false);

/// <summary>One export of a session to a service.</summary>
public sealed record ExportJobDTO(
    Guid Id,
    Guid SessionId,
    string Provider,
    ExportJobStatus Status,
    string? RemoteUrl,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Limits shared by the API and its callers.</summary>
public static class ExportLimits
{
    public const int MaximumFileBytes = 10 * 1024 * 1024;
    public const int MaximumNameLength = 255;
    public const int MaximumDescriptionLength = 2000;
    public const int MaximumReturnPathLength = 500;
}
