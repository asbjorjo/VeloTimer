using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;

namespace VeloTime.Mcp.Tools;

/// <summary>
/// Public track reads (docs/mcp-server-plan.md "Tracks (public)"). They call the APIs without a token, so they return
/// exactly what the website shows anyone: published tracks only, and public rider profiles only.
/// </summary>
[McpServerToolType]
public sealed class TrackTools(VeloTimeApis apis)
{
    private static string? Text(Guid? value) => value?.ToString();
    private static string? Text(int? value) => value?.ToString(CultureInfo.InvariantCulture);
    private static string? Text(DateTimeOffset? value) => value?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    [McpServerTool(Name = "list_facilities", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("The tracks (facilities) VeloTime publishes, ordered by name: id, name, IANA time zone for local times, current sport, and location details.")]
    public Task<string> ListFacilities(CancellationToken cancellationToken) =>
        McpCalls.Json(() => apis.FacilitiesPublic.ListFacilitiesAsync("website", cancellationToken));

    [McpServerTool(Name = "get_facility", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("One track and its course layouts as they are now: segments in track order with their length in metres and their start and end timing points (course points). Samples in sessions refer to these course point ids.")]
    public async Task<string> GetFacility(
        [Description("The facility id from list_facilities.")] Guid facilityId,
        CancellationToken cancellationToken = default)
    {
        var facility = await McpCalls.Required(() => apis.FacilitiesPublic.GetFacilityAsync(facilityId, cancellationToken));
        var layouts = await McpCalls.Required(() => apis.FacilitiesPublic.ListFacilityLayoutsAsync(facilityId, null, cancellationToken));
        return McpJson.Write(new { facility, layouts });
    }

    [McpServerTool(Name = "get_current_conditions", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("A track's atmospheric conditions now: air density (kg/m³) against its 30-day mean, pressure (Pa), temperature (K), relative humidity (0-1), wind, and their sources. Lower air density means faster times. Always show the attribution (MET Norway, CC BY 4.0) when it is set. Null when there is no recent reading.")]
    public async Task<string> GetCurrentConditions(
        [Description("The facility id from list_facilities.")] Guid facilityId,
        CancellationToken cancellationToken = default)
    {
        var conditions = await McpCalls.Optional(() => apis.ConditionsPublic.GetFacilityConditionsAsync(facilityId, cancellationToken));
        return McpJson.Write(new { conditions });
    }

    [McpServerTool(Name = "get_density_forecast", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("MET Norway's forecast for a track's next 48 hours: air density (kg/m³) per hour against the 30-day mean, pressure (Pa), temperature (K), relative humidity (0-1) and wind. Lower air density means faster times; indoors it moves almost only with pressure, so a passing low means thin air. In a hall with a sensor the hours ahead hold the sensor's current temperature and humidity while the mean may be the sensor's own history, so compare the hours with each other before the mean. Times are UTC hour starts: use the track's time zone from list_facilities. Always show the attribution (MET Norway, CC BY 4.0). Null when there is no recent forecast.")]
    public async Task<string> GetDensityForecast(
        [Description("The facility id from list_facilities.")] Guid facilityId,
        CancellationToken cancellationToken = default)
    {
        var forecast = await McpCalls.Optional(() => apis.ConditionsPublic.GetFacilityConditionsForecastAsync(facilityId, cancellationToken));
        return McpJson.Write(new { forecast });
    }

    [McpServerTool(Name = "list_statistics_items", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("The statistics items (result types such as flying 200 m, 250 m lap or 4000 m) and the configurations that define them per track, with their ids. Use an item id in the leaderboard and rider tools.")]
    public Task<string> ListStatisticsItems(CancellationToken cancellationToken) =>
        McpCalls.Json(() => apis.Public.GetPublicStatisticsDiscoveryAsync(cancellationToken));

    [McpServerTool(Name = "get_leaderboard", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("A track's leaderboard for one statistics item over a period: the best result per public rider, best first.")]
    public Task<string> GetLeaderboard(
        [Description("The facility id from list_facilities.")] Guid facilityId,
        [Description("The statistics item id; the track's default item when left out.")] Guid? itemId = null,
        [Description("Start of the period, UTC ISO 8601.")] DateTimeOffset? from = null,
        [Description("End of the period, UTC ISO 8601.")] DateTimeOffset? to = null,
        [Description("Rows, 1 to 50 (default 20).")] int? limit = null,
        [Description("Leave out derny-paced results.")] bool? excludeDernyPaced = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Public.GetPublicFacilityLeaderboardAsync(facilityId.ToString(), Text(itemId), Text(from), Text(to),
            Text(Math.Clamp(limit ?? 20, 1, 50)), null, null, excludeDernyPaced is true ? "true" : null, null, cancellationToken));

    [McpServerTool(Name = "get_latest_results", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("A track's latest results for one statistics item, newest first, public riders only.")]
    public Task<string> GetLatestResults(
        [Description("The facility id from list_facilities.")] Guid facilityId,
        [Description("The statistics item id; the track's default item when left out.")] Guid? itemId = null,
        [Description("Rows, 1 to 50 (default 20).")] int? limit = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Public.GetPublicFacilityLatestEntriesAsync(facilityId.ToString(), Text(itemId),
            Text(Math.Clamp(limit ?? 20, 1, 50)), null, null, null, null, null, null, cancellationToken));

    [McpServerTool(Name = "get_hall_of_fame", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("The all-time Hall of Fame: best public riders per category, optionally for one track, gender or age group. Without a category it lists the categories to choose from.")]
    public async Task<string> GetHallOfFame(
        [Description("A category key from the list returned without one.")] string? category = null,
        [Description("Only this track (facility id).")] Guid? facilityId = null,
        [Description("Gender filter as the categories list names it.")] string? gender = null,
        [Description("Age group filter as the categories list names it.")] string? ageGroup = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(category))
            return await McpCalls.Json(() => apis.Public.GetHallOfFameCategoriesAsync(null, Text(facilityId), cancellationToken));
        return await McpCalls.Json(() => apis.Public.GetHallOfFameAsync(category, Text(facilityId), null, gender, ageGroup, cancellationToken));
    }

    [McpServerTool(Name = "get_best_results", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("The best result per statistics item in a period (for example today at a track), public riders only. Without a sign-in the period must be all time, or start (and end, when given) at midnight in the track's time zone, from yesterday on.")]
    public Task<string> GetBestResults(
        [Description("Only this track (facility id).")] Guid? facilityId = null,
        [Description("Start of the period, UTC ISO 8601.")] DateTimeOffset? from = null,
        [Description("End of the period, UTC ISO 8601.")] DateTimeOffset? to = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Public.GetBestStatisticsResultsAsync(facilityId, from, to, null, cancellationToken));

    [McpServerTool(Name = "get_activity", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("How busy a track (or all tracks) was in a period: public sessions, riders and distance (metres), plus riders on track now.")]
    public Task<string> GetActivity(
        [Description("Start of the period, UTC ISO 8601.")] DateTimeOffset from,
        [Description("End of the period, UTC ISO 8601; now when left out.")] DateTimeOffset? to = null,
        [Description("Only this track (facility id).")] Guid? facilityId = null,
        CancellationToken cancellationToken = default) =>
        McpCalls.Json(() => apis.Public.GetActivitySummaryAsync(from, to, facilityId, null, cancellationToken));

    [McpServerTool(Name = "get_busy_hours", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("When a track is usually busy: average riders on track per local weekday (1 = Monday, 7 = Sunday) and hour in the track's time zone, over the last whole weeks up to this Monday, plus public riders on track now. Hours not listed were empty or almost empty. Every session counts in the averages, as numbers only.")]
    public async Task<string> GetBusyHours(
        [Description("The facility id from list_facilities.")] Guid facilityId,
        [Description("Whole weeks to average over, 4 to 26 (default 8).")] int? weeks = null,
        CancellationToken cancellationToken = default)
    {
        var facility = await McpCalls.Required(() => apis.FacilitiesPublic.GetFacilityAsync(facilityId, cancellationToken));
        var busyHours = await McpCalls.Required(() => apis.Public.GetPublicFacilityBusyHoursAsync(facilityId,
            Math.Clamp(weeks ?? 8, 4, 26), facility.TimeZone, cancellationToken));
        var now = await McpCalls.Required(() => apis.Public.GetActivitySummaryAsync(
            DateTimeOffset.UtcNow.AddMinutes(-10), null, facilityId, null, cancellationToken));
        return McpJson.Write(new { busyHours, ridersOnTrackNow = now.ActiveNow, now.ActiveWindow });
    }

    [McpServerTool(Name = "get_conditions_profile", ReadOnly = true, OpenWorld = false, Idempotent = true)]
    [Description("When the air at a track is usually thin (fast): air density (kg/m³) per local weekday (1 = Monday) and hour and per month over a period, the share of hours below the 30-day mean before them, and the fastest days. Lower air density means faster times. Always show the attribution (MET Norway, CC BY 4.0) when it is set.")]
    public async Task<string> GetConditionsProfile(
        [Description("The facility id from list_facilities.")] Guid facilityId,
        [Description("Start of the period, UTC ISO 8601; 365 days before the end when left out.")] DateTimeOffset? from = null,
        [Description("End of the period, UTC ISO 8601; now when left out. At most 400 days after from.")] DateTimeOffset? to = null,
        CancellationToken cancellationToken = default)
    {
        var facility = await McpCalls.Required(() => apis.FacilitiesPublic.GetFacilityAsync(facilityId, cancellationToken));
        return await McpCalls.Json(() => apis.Public.GetPublicFacilityConditionsProfileAsync(facilityId, from, to, facility.TimeZone, cancellationToken));
    }
}
