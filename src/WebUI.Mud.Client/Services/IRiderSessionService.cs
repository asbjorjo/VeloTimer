using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Riding sessions (docs/rider-sessions-plan.md). <c>riderId</c> null means the signed-in rider's own sessions
/// (<c>/me</c>); a rider id reads that rider's sessions as their coach (api/access-contract.md "Coach access (phase 3)"),
/// read-only. Quantities are SI units.
/// </summary>
public interface IRiderSessionService
{
    Task<RiderSessionsPageDTO> ListAsync(Guid? riderId, Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>The session, or null when it is unknown or another rider's.</summary>
    Task<RiderSessionDetailDTO?> GetAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RiderSessionEntryDTO>> GetEntriesAsync(Guid? riderId, Guid id, Guid? statisticsItemId, CancellationToken cancellationToken = default);

    Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>The session's samples wholly inside <paramref name="from"/>–<paramref name="to"/> (one set), in time order.</summary>
    Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid? riderId, Guid id, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>The parts of a Multi result (its parent item's results inside it) in time order, with intermediate times.</summary>
    Task<IReadOnlyList<RiderSessionEntryDTO>> GetPartsAsync(Guid? riderId, Guid id, Guid entryId, CancellationToken cancellationToken = default);

    /// <summary>The session's sets with their speed lines and its fastest flying efforts, without the samples.</summary>
    Task<RiderSessionSetsDTO> GetSetsAsync(Guid? riderId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>The rider's best per session for one item over their latest sessions, oldest first; <paramref name="from"/> and
    /// <paramref name="to"/> keep only sessions that overlap that range (either end open).</summary>
    Task<RiderItemTrendDTO> GetTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default);

    /// <summary>Sprint drop-off per session for one item over the rider's latest sessions, oldest first; empty when the
    /// item has no configuration with the sprint breakdown on (docs/sprint-breakdown-plan.md). <paramref name="maxSeconds"/>
    /// keeps only efforts up to that time, the rider's threshold for a sprint effort; null counts every valid result. <paramref name="from"/> and
    /// <paramref name="to"/> keep only sessions that overlap that range.</summary>
    Task<RiderDropOffTrendDTO> GetDropOffTrendAsync(Guid? riderId, Guid statisticsItemId, int limit, double? maxSeconds, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default);

    /// <summary>The rider's selected statistics items in their order; empty means every item ridden.</summary>
    Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(Guid? riderId, CancellationToken cancellationToken = default);

    /// <summary>Replaces the signed-in rider's own selection (coaches cannot edit it, decision 5).</summary>
    Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default);

    /// <summary>A coached rider's profile name for the switcher, or null when the rider has no statistics profile.</summary>
    Task<RiderProfileDTO?> GetRiderProfileAsync(Guid riderId, CancellationToken cancellationToken = default);

    /// <summary>The rider's all-time best per statistics item and their lap count.</summary>
    Task<RiderPersonalBestsDTO> GetPersonalBestsAsync(Guid? riderId, CancellationToken cancellationToken = default);

    /// <summary>The rider's best results for one item that do not overlap in time, best first.</summary>
    Task<RiderItemTopResultsDTO> GetTopResultsAsync(Guid? riderId, Guid statisticsItemId, int limit, CancellationToken cancellationToken = default);

    /// <summary>The rider's sessions, distance and time per <c>day</c>, <c>week</c> or <c>month</c> in an IANA time zone
    /// (docs/rider-overview-plan.md); <paramref name="to"/> null means now.</summary>
    Task<RiderActivitySeriesDTO> GetActivityAsync(Guid? riderId, DateTimeOffset from, DateTimeOffset? to, string bucket, string timeZone,
        CancellationToken cancellationToken = default);
}

/// <summary>Shared routes and query building for the BFF and its browser client.</summary>
public static class RiderSessionRoutes
{
    public const string Sessions = "api/me/sessions";
    public const string SelectedItems = "api/me/session-items";
    public const int TrendSessions = 30;
    public const int PageSize = 20;
    public const int TopResults = 10;
    public const int MaxTopResults = 50;

    /// <summary>The query parameter that carried a coached rider before the coaching area; old links redirect.</summary>
    public const string RiderQuery = "rider";

    /// <summary><c>api/me</c> for the signed-in rider, <c>api/riders/{riderId}</c> for a coached rider.</summary>
    public static string Root(Guid? riderId) => riderId is { } rider ? $"api/riders/{rider:D}" : "api/me";

    public static string SessionsUrl(Guid? riderId) => $"{Root(riderId)}/sessions";

    public static string SelectedItemsUrl(Guid? riderId) => $"{Root(riderId)}/session-items";

    public static string ProfileUrl(Guid riderId) => $"{Root(riderId)}/profile";

    public static string TrendUrl(Guid statisticsItemId, int limit, Guid? riderId = null, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        $"{Root(riderId)}/items/{statisticsItemId:D}/session-bests?limit={limit}" + Range(from, to);

    public static string DropOffUrl(Guid statisticsItemId, int limit, Guid? riderId = null, double? maxSeconds = null, DateTimeOffset? from = null,
        DateTimeOffset? to = null) =>
        $"{Root(riderId)}/items/{statisticsItemId:D}/drop-off?limit={limit}"
        + (maxSeconds is { } seconds ? $"&maxSeconds={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : "")
        + Range(from, to);

    /// <summary>The <c>&amp;from=</c> and <c>&amp;to=</c> query parts as UTC round-trip instants, or empty.</summary>
    private static string Range(DateTimeOffset? from, DateTimeOffset? to) =>
        (from is { } start ? $"&from={Uri.EscapeDataString(start.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture))}" : "")
        + (to is { } end ? $"&to={Uri.EscapeDataString(end.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture))}" : "");

    /// <summary>The session's samples, or with a range only those wholly inside it.</summary>
    public static string SamplesUrl(Guid sessionId, Guid? riderId = null, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        $"{SessionsUrl(riderId)}/{sessionId:D}/samples" + (from is null && to is null ? "" : "?" + Range(from, to)[1..]);

    public static string PartsUrl(Guid sessionId, Guid entryId, Guid? riderId = null) => $"{SessionsUrl(riderId)}/{sessionId:D}/entries/{entryId:D}/parts";

    public static string SetsUrl(Guid sessionId, Guid? riderId = null) => $"{SessionsUrl(riderId)}/{sessionId:D}/sets";

    public static string PersonalBestsUrl(Guid? riderId) => $"{Root(riderId)}/personal-bests";

    public static string TopResultsUrl(Guid statisticsItemId, int limit, Guid? riderId = null) =>
        $"{Root(riderId)}/items/{statisticsItemId:D}/personal-bests?limit={limit}";

    /// <summary>The personal bests page, for the signed-in rider or, under <c>/coach/riders/{id}</c>, a coached rider.</summary>
    public static string PersonalBestsPage(Guid? riderId) => riderId is { } rider ? $"{RiderRoutes.CoachRider(rider)}/personal-bests" : RiderRoutes.PersonalBests;

    /// <summary>The session's results as CSV, served by the BFF as a file download.</summary>
    public static string CsvUrl(Guid sessionId, Guid? riderId = null) => $"{SessionsUrl(riderId)}/{sessionId:D}/entries.csv";

    /// <summary>The session as an activity file (<c>fit</c> or <c>tcx</c>) for Strava, Garmin and other training logs
    /// (docs/session-export-plan.md), served by the BFF as a file download.
    /// <paramref name="lapPoints"/> are the course points that start a new lap; none for the layout's lap line.</summary>
    public static string ActivityUrl(Guid sessionId, string format, Guid? riderId = null, IReadOnlyList<Guid>? lapPoints = null) =>
        $"{SessionsUrl(riderId)}/{sessionId:D}/activity.{format}"
        + (lapPoints is { Count: > 0 } ? "?" + string.Join('&', lapPoints.Select(point => $"{SessionLapPoints.QueryName}={point:D}")) : "");

    public static string ActivitySeriesUrl(Guid? riderId, DateTimeOffset from, DateTimeOffset? to, string bucket, string timeZone)
    {
        var query = new List<string> { $"from={Instant(from)}", $"bucket={Uri.EscapeDataString(bucket)}", $"timeZone={Uri.EscapeDataString(timeZone)}" };
        if (to is { } end) query.Add($"to={Instant(end)}");
        return $"{Root(riderId)}/activity?{string.Join('&', query)}";
    }

    private static string Instant(DateTimeOffset value) =>
        Uri.EscapeDataString(value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));

    public static string ListUrl(Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize, Guid? riderId = null)
    {
        var query = new List<string> { $"offset={offset}", $"pageSize={pageSize}" };
        if (facilityId is { } facility) query.Add($"facilityId={facility:D}");
        if (from is { } start) query.Add($"from={Uri.EscapeDataString(start.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture))}");
        if (to is { } end) query.Add($"to={Uri.EscapeDataString(end.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture))}");
        return $"{SessionsUrl(riderId)}?{string.Join('&', query)}";
    }

    /// <summary>The session list page, for the signed-in rider or, under <c>/coach/riders/{id}</c>, a coached rider.</summary>
    public static string ListPage(Guid? riderId) => riderId is { } rider ? $"{RiderRoutes.CoachRider(rider)}/sessions" : RiderRoutes.Sessions;

    /// <summary>A session detail page, keeping the coached rider in the path.</summary>
    public static string DetailPage(Guid sessionId, Guid? riderId) =>
        riderId is { } rider ? $"{RiderRoutes.CoachRider(rider)}/sessions/{sessionId:D}" : $"{RiderRoutes.Sessions}/{sessionId:D}";

    /// <summary>The rider id in a <c>?rider=</c> query value, or null for the signed-in rider.</summary>
    public static Guid? ParseRider(string? value) => Guid.TryParse(value, out var rider) && rider != Guid.Empty ? rider : null;
}
