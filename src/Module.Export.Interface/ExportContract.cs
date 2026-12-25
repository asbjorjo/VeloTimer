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
/// <param name="AutoExport">New sessions are sent automatically once they close (docs/session-export-plan.md, phase 3).</param>
/// <param name="AutoExportAvailable">This deployment can send automatically (it receives session events).</param>
public sealed record ExportConnectionDTO(string Provider, ExportConnectionStatus Status, DateTimeOffset? ConnectedAt, string? RemoteAccountId,
    bool AutoExport = false, bool AutoExportAvailable = false);

/// <summary>
/// How activity titles and descriptions are written when Export writes them itself (automatic sends and updates after a
/// recompute): the rider's language and units, as the WebUI shows them.
/// </summary>
/// <param name="Language">UI language: <c>en</c> or <c>nb-NO</c>.</param>
/// <param name="NumberLocale">Culture for numbers, for example <c>nb-NO</c> or <c>en-GB</c>.</param>
/// <param name="DistanceUnit"><c>m</c> or <c>ft</c>.</param>
/// <param name="SpeedUnit"><c>km/h</c>, <c>mph</c> or <c>m/s</c>.</param>
public sealed record ExportTextSettings(string Language, string NumberLocale, string DistanceUnit, string SpeedUnit);

/// <summary>Turns automatic sending to a service on or off. <paramref name="Text"/> is required to turn it on.</summary>
/// <param name="Enabled">Send each new session once it closes. Sessions that started before this is turned on are not sent.</param>
/// <param name="Text">How Export writes the activity title and description.</param>
public sealed record UpdateAutoExportRequest(bool Enabled, ExportTextSettings? Text);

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
/// <param name="Text">The rider's language and units; kept on the connection, so a later update of the title and
/// description after a recompute is written the same way.</param>
public sealed record QueueSessionExportRequest(string Provider, string Format, byte[] File, string Name, string? Description, string ContentHash,
    bool HasPositions = false, bool Again = false, ExportTextSettings? Text = null);

/// <summary>One export of a session to a service.</summary>
/// <param name="Automatic">Sent by auto-export rather than by the rider.</param>
/// <param name="OutOfDate">The session changed after it was sent (a recompute): the service can't replace the
/// activity's data, so only its title and description were updated. Delete the activity on the service and send again
/// to replace it.</param>
public sealed record ExportJobDTO(
    Guid Id,
    Guid SessionId,
    string Provider,
    ExportJobStatus Status,
    string? RemoteUrl,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool Automatic = false,
    bool OutOfDate = false);

/// <summary>The course points a rider's exported laps start at for one facility (api/export-contract.md "Laps"): the session
/// page starts with them and automatic sends use them. A facility without a saved choice uses the layout's lap line.</summary>
/// <param name="FacilityId">The facility whose course the points are on.</param>
/// <param name="CoursePointIds">The chosen course points; empty for the lap line.</param>
public sealed record ExportLapPointsDTO(Guid FacilityId, IReadOnlyList<Guid> CoursePointIds);

/// <summary>Replaces the rider's saved lap points for a facility.</summary>
/// <param name="CoursePointIds">At most <see cref="ExportLimits.MaximumLapPoints"/> course points; empty goes back to the
/// lap line.</param>
public sealed record UpdateExportLapPointsRequest(IReadOnlyList<Guid> CoursePointIds);

/// <summary>Limits shared by the API and its callers.</summary>
public static class ExportLimits
{
    public const int MaximumFileBytes = 10 * 1024 * 1024;
    public const int MaximumNameLength = 255;
    public const int MaximumDescriptionLength = 2000;
    public const int MaximumReturnPathLength = 500;
    /// <summary>Course points laps can start at, per export and per saved choice.</summary>
    public const int MaximumLapPoints = 20;
    /// <summary>Facilities one rider can save lap points for.</summary>
    public const int MaximumLapPointFacilities = 100;
}

/// <summary>The values <see cref="ExportTextSettings"/> accepts.</summary>
public static class ExportTextOptions
{
    public static readonly IReadOnlyList<string> Languages = ["en", "nb-NO"];
    public static readonly IReadOnlyList<string> DistanceUnits = ["m", "ft"];
    public static readonly IReadOnlyList<string> SpeedUnits = ["km/h", "mph", "m/s"];

    public static bool IsValid(ExportTextSettings? text) => text is not null
        && Languages.Contains(text.Language) && DistanceUnits.Contains(text.DistanceUnit) && SpeedUnits.Contains(text.SpeedUnit)
        && !string.IsNullOrWhiteSpace(text.NumberLocale) && text.NumberLocale.Length <= 35;
}
