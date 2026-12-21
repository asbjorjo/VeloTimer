using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using VeloTime.Module.Common;

namespace VeloTime.Mcp.Tools;

/// <summary>
/// The rider's and coach's reads (docs/mcp-server-plan.md "Rider and coach"). Every tool reads the signed-in rider
/// unless <c>riderId</c> names a rider who invited the caller as coach; Statistics checks that on every call.
/// </summary>
[McpServerToolType]
public sealed class RiderTools(VeloTimeApis apis, IHttpContextAccessor accessor)
{
    private const string RiderIdHelp = "A coached rider's id from whoami; leave out for the signed-in rider.";

    private Guid Rider(Guid? riderId) =>
        riderId ?? (accessor.HttpContext is { } context ? AdministrationAuthorization.UserId(context.User) : null)
        ?? throw new McpException("No signed-in rider.");

    [McpServerTool(Name = "whoami", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("The signed-in rider (id, profile name, whether the profile is public) and the riders they coach. Use a coached rider's id as riderId in the other rider tools.")]
    public async Task<string> WhoAmI(CancellationToken cancellationToken)
    {
        var me = Rider(null);
        var profile = await McpCalls.Optional(() => apis.Rider.GetRiderProfileAsync(me, cancellationToken));
        var coached = await McpCalls.Required(() => apis.Rider.ListCoachedRidersAsync(cancellationToken));
        return McpJson.Write(new { riderId = me, profile, coachedRiders = coached });
    }

    [McpServerTool(Name = "list_sessions", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("A rider's riding sessions with at least one valid result, newest first: track (facilityId), start and end, distance, moving time, speeds and the best result per statistics item. Page with offset and nextOffset.")]
    public Task<string> ListSessions(
        [Description(RiderIdHelp)] Guid? riderId = null,
        [Description("Only sessions at this track (facility id from list_facilities).")] Guid? facilityId = null,
        [Description("Only sessions overlapping this range: start, UTC ISO 8601.")] DateTimeOffset? from = null,
        [Description("End of the range, UTC ISO 8601.")] DateTimeOffset? to = null,
        [Description("Skip this many sessions (from nextOffset).")] int? offset = null,
        [Description("Sessions per page, 1 to 50 (default 20).")] int? pageSize = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Rider.ListRiderRidingSessionsAsync(Rider(riderId), facilityId, from, to, offset,
            Math.Clamp(pageSize ?? 20, 1, 50), cancellationToken));

    [McpServerTool(Name = "get_session", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("One whole session: summary with the best result per statistics item, its sets (riding between track exits) with speed lines and fastest flying efforts, and the atmospheric conditions during it (null when none were recorded).")]
    public async Task<string> GetSession(
        [Description("The session id from list_sessions.")] Guid sessionId,
        [Description(RiderIdHelp)] Guid? riderId = null,
        CancellationToken cancellationToken = default)
    {
        var rider = Rider(riderId);
        var session = await McpCalls.Required(() => apis.Rider.GetRiderRidingSessionAsync(rider, sessionId, cancellationToken));
        var sets = await McpCalls.Optional(() => apis.Rider.ListRiderRidingSessionSetsAsync(rider, sessionId, cancellationToken));
        var conditions = await McpCalls.Optional(() => apis.Rider.GetRiderRidingSessionConditionsAsync(rider, sessionId, cancellationToken));
        return McpJson.Write(new { session, sets, conditions });
    }

    [McpServerTool(Name = "get_session_results", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("Every result in a session in time order (for example each flying 200 m or 250 m lap), optionally for one statistics item.")]
    public Task<string> GetSessionResults(
        [Description("The session id from list_sessions.")] Guid sessionId,
        [Description("Only this statistics item (id from list_statistics_items or a session's items).")] Guid? itemId = null,
        [Description(RiderIdHelp)] Guid? riderId = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Rider.ListRiderRidingSessionEntriesAsync(Rider(riderId), sessionId, itemId, cancellationToken));

    [McpServerTool(Name = "get_session_laps", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("Every split and lap (sample) of a session in time order, for pacing questions. A sample whose start and end point are the same is a full lap. At most 5000; narrow with from and to (one set).")]
    public Task<string> GetSessionLaps(
        [Description("The session id from list_sessions.")] Guid sessionId,
        [Description(RiderIdHelp)] Guid? riderId = null,
        [Description("Only samples wholly inside this range: start, UTC ISO 8601.")] DateTimeOffset? from = null,
        [Description("End of the range, UTC ISO 8601.")] DateTimeOffset? to = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Rider.ListRiderRidingSessionSamplesAsync(Rider(riderId), sessionId, from, to, cancellationToken));

    [McpServerTool(Name = "get_personal_bests", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("Without itemId: the rider's all-time best valid result per statistics item and their lap count. With itemId: the rider's best results for that item that do not overlap in time, best first, with when and where.")]
    public Task<string> GetPersonalBests(
        [Description(RiderIdHelp)] Guid? riderId = null,
        [Description("A statistics item id for its top results.")] Guid? itemId = null,
        [Description("Top results to return for itemId, 1 to 50 (default 10).")] int? limit = null,
        CancellationToken cancellationToken = default) =>
        itemId is { } item
            ? McpCalls.Json(() => apis.Rider.GetRiderItemTopResultsAsync(Rider(riderId), item, Math.Clamp(limit ?? 10, 1, 50), cancellationToken))
            : McpCalls.Json(() => apis.Rider.GetRiderPersonalBestsAsync(Rider(riderId), cancellationToken));

    [McpServerTool(Name = "get_progress", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("How a rider's results for one statistics item developed: the best valid result in each of their latest sessions (at most 100), oldest first.")]
    public Task<string> GetProgress(
        [Description("The statistics item id.")] Guid itemId,
        [Description(RiderIdHelp)] Guid? riderId = null,
        [Description("Only sessions overlapping this range: start, UTC ISO 8601.")] DateTimeOffset? from = null,
        [Description("End of the range, UTC ISO 8601.")] DateTimeOffset? to = null,
        [Description("Latest sessions to include, 1 to 100 (default 30).")] int? limit = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Rider.GetRiderItemSessionTrendAsync(Rider(riderId), itemId, Math.Clamp(limit ?? 30, 1, 100), from, to,
            cancellationToken));

    [McpServerTool(Name = "get_sprint_drop_off", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("How much a rider's sprint efforts for one statistics item fade from first to last split, per session (at most 100), oldest first.")]
    public Task<string> GetSprintDropOff(
        [Description("The statistics item id (a sprint such as the flying 200 m).")] Guid itemId,
        [Description(RiderIdHelp)] Guid? riderId = null,
        [Description("Only efforts up to this many seconds.")] double? maxSeconds = null,
        [Description("Only sessions overlapping this range: start, UTC ISO 8601.")] DateTimeOffset? from = null,
        [Description("End of the range, UTC ISO 8601.")] DateTimeOffset? to = null,
        [Description("Latest sessions to include, 1 to 100 (default 30).")] int? limit = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Rider.GetRiderItemDropOffTrendAsync(Rider(riderId), itemId, Math.Clamp(limit ?? 30, 1, 100), maxSeconds,
            from, to, cancellationToken));

    [McpServerTool(Name = "get_results_vs_conditions", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("A rider's best result per session for one statistics item against air density (kg/m³) during it, with conditions-adjusted times, latest sessions first (at most 500). Lower air density means faster times. Adjusted times normalise to each result's own track's average density unless a reference is given: another track (referenceFacilityId) and/or its current conditions (referenceConditions Current), or custom values in one of these combinations: referenceAirDensity alone; referencePressure with referenceTemperature; referenceSeaLevelPressure with referenceElevation and referenceTemperature; referenceElevation with an optional referenceTemperature (standard atmosphere). referenceHumidity can go with any custom combination but the density. The answer's reference says what was used.")]
    public Task<string> GetResultsVsConditions(
        [Description("The statistics item id.")] Guid itemId,
        [Description(RiderIdHelp)] Guid? riderId = null,
        [Description("Only sessions overlapping this range: start, UTC ISO 8601.")] DateTimeOffset? from = null,
        [Description("End of the range, UTC ISO 8601.")] DateTimeOffset? to = null,
        [Description("Latest sessions to include, 1 to 500 (default 100).")] int? limit = null,
        [Description("Normalise to this track (list_facilities) instead of each result's own.")] Guid? referenceFacilityId = null,
        [Description("Average (default: the track's mean over the analysed period) or Current (its latest hour, within a day).")] string? referenceConditions = null,
        [Description("Custom reference air density, kg/m³ (0.5-1.6).")] double? referenceAirDensity = null,
        [Description("Custom reference elevation, metres (-500 to 5000).")] double? referenceElevation = null,
        [Description("Custom reference pressure at the track, pascals.")] double? referencePressure = null,
        [Description("Custom reference pressure reduced to sea level (as weather reports give it), pascals.")] double? referenceSeaLevelPressure = null,
        [Description("Custom reference temperature, kelvin.")] double? referenceTemperature = null,
        [Description("Custom reference relative humidity, a fraction 0-1 (dry air when left out).")] double? referenceHumidity = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Rider.GetRiderItemConditionsAnalysisAsync(Rider(riderId), itemId, referenceFacilityId, referenceConditions!,
            referenceAirDensity, referenceElevation, referencePressure, referenceSeaLevelPressure, referenceTemperature, referenceHumidity,
            Math.Clamp(limit ?? 100, 1, 500), from, to, cancellationToken));

    [McpServerTool(Name = "get_live_session", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("The session the rider is riding now, with every split, lap and result so far; null when they are not riding. A session is live until an hour after its last passing.")]
    public async Task<string> GetLiveSession(
        [Description(RiderIdHelp)] Guid? riderId = null,
        CancellationToken cancellationToken = default)
    {
        var live = await McpCalls.Optional(() => apis.Rider.GetRiderLiveSessionAsync(Rider(riderId), null, cancellationToken));
        return McpJson.Write(new { live });
    }
}
