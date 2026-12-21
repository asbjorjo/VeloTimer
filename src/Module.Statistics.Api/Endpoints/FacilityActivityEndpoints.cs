using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Npgsql;
using NpgsqlTypes;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A facility's riding activity for the facility admin overview (docs/facility-admin-overview-plan.md,
/// api/statistics-facility-activity-contract.md). Every session at the facility counts, private profiles and unowned
/// transponders included, as numbers only. <c>Facility.Overview</c> is the entry gate; each read needs
/// <c>facility.manage</c>, <c>timing.view</c> or <c>timing.manage</c> on the facility. On PostgreSQL the buckets are
/// grouped in SQL over <c>ix_riding_session_facility_time</c>; other providers (SQLite test hosts) group in memory.
/// The grouped rows (not the answer, so access, now-counts and averages stay per request) are reused through
/// <see cref="FacilityActivityCache"/>.
/// </summary>
internal static class FacilityActivityEndpoints
{
    internal const int MaximumHeatmapWeeks = 26;
    /// <summary>The longest heatmap period by dates or buckets: 60 weeks, as the longest series.</summary>
    internal static readonly TimeSpan MaximumHeatmapPeriod = TimeSpan.FromDays(7 * 60);
    /// <summary>
    /// The longest a riding session is assumed to run: bounds <c>time_end</c> above too, so the facility/time index
    /// reads only the period even when it lies far in the past. Sessions end after a short gap between passings, so
    /// real ones last hours.
    /// </summary>
    internal static readonly TimeSpan LongestSession = TimeSpan.FromDays(2);
    private static readonly string[] ReadPermissions =
        [AccessPermissions.FacilityManage, AccessPermissions.TimingView, AccessPermissions.TimingManage];

    internal static void MapFacilityActivityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var activity = endpoints.MapGroup("/admin/facilities/{facilityId:guid}/activity")
            .RequireAuthorization(AccessPolicies.FacilityOverview)
            .WithTags(["FacilityActivity"]);
        activity.MapGet("", GetSeries)
            .WithName("GetFacilityActivity")
            .WithSummary("Riders, sessions, distance and ride time at a facility per local hour, day or week, with the period before")
            .WithDescription("Returns the last `count` buckets in the facility's time zone ending with the current one, or, with `from` and `to`, the buckets from the one holding `from` up to `to` (exclusive); and as many buckets before them. Distances are in metres.")
            .Produces<FacilityActivitySeriesDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        activity.MapGet("heatmap", GetHeatmap)
            .WithName("GetFacilityActivityHeatmap")
            .WithSummary("Average riders on track at a facility per local weekday and hour over a period")
            .WithDescription("The period is `from` to `to` (capped at now) when given, else the last `count` buckets of `bucket` up to now (the activity series' period), else the last `weeks` whole weeks up to today's local midnight.")
            .Produces<FacilityActivityHeatmapDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    internal static void MapFacilityAttentionEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/admin/facilities/{facilityId:guid}/attention", GetAttention)
            .RequireAuthorization(AccessPolicies.FacilityOverview)
            .WithTags(["FacilityActivity"])
            .WithName("GetFacilityAttention")
            .WithSummary("Transponders with a low battery warning in their latest session at a facility, and recomputes queued for it")
            .Produces<FacilityAttentionDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

    internal const int MaximumAttentionDays = 30;

    private static async Task<Results<Ok<FacilityAttentionDTO>, ValidationProblem, ForbidHttpResult>> GetAttention(
        Guid facilityId, HttpContext http, ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage,
        CancellationToken cancellationToken, int days = 14)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await MayReadAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        if (days < 1 || days > MaximumAttentionDays)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["days"] = [$"Use 1 to {MaximumAttentionDays} days."] });
        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var since = (now - TimeSpan.FromDays(days)).UtcDateTime;

        // A warning matters while it is the transponder's latest session here: a good session after it clears it.
        var warnings = await storage.Set<TransponderBatteryWarning>().AsNoTracking()
            .Where(warning => warning.FacilityId == facilityId && warning.SessionStartUtc >= since)
            .Select(warning => new { warning.TransponderId, warning.SessionId })
            .ToListAsync(cancellationToken);
        var flagged = warnings.Select(warning => warning.TransponderId).Distinct().ToList();
        var latest = flagged.Count == 0 ? [] : await storage.Set<RidingSession>().AsNoTracking()
            .Where(session => session.FacilityId == facilityId && flagged.Contains(session.TransponderId) && session.TimeEnd >= since)
            .GroupBy(session => session.TransponderId)
            .Select(group => group.OrderByDescending(session => session.TimeStart).Select(session => session.Id).First())
            .ToListAsync(cancellationToken);
        var warned = warnings.Select(warning => warning.SessionId).ToHashSet();
        var low = warnings.Where(warning => latest.Contains(warning.SessionId) && warned.Contains(warning.SessionId))
            .Select(warning => warning.TransponderId).Distinct().Order().ToList();

        var recomputes = await storage.Set<RecomputeRequest>().AsNoTracking()
            .CountAsync(request => request.FacilityId == facilityId, cancellationToken);
        var lastPassing = await storage.Set<RidingSession>().AsNoTracking().Where(session => session.FacilityId == facilityId)
            .MaxAsync(session => (DateTime?)session.TimeEnd, cancellationToken);
        return TypedResults.Ok(new FacilityAttentionDTO(facilityId, days, low, recomputes,
            lastPassing is { } last ? new DateTimeOffset(DateTime.SpecifyKind(last, DateTimeKind.Utc)) : null, now));
    }

    private static async Task<bool> MayReadAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, Guid facilityId,
        CancellationToken cancellationToken) =>
        (await access.GetAsync(user, cancellationToken)).HasAnyOf(AccessScope.Facility(facilityId), ReadPermissions);

    private static async Task<Results<Ok<FacilityActivitySeriesDTO>, ValidationProblem, ForbidHttpResult>> GetSeries(
        Guid facilityId, HttpContext http, ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage,
        HybridCache cache, IConfiguration configuration,
        CancellationToken cancellationToken, string bucket = FacilityActivityBuckets.Day, int count = 30,
        string timeZone = FacilityTimeZone.Default, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await MayReadAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        var errors = new Dictionary<string, string[]>();
        var maximum = FacilityActivityBuckets.MaximumCount(bucket);
        if (!FacilityTimeZone.IsValid(timeZone)) errors["timeZone"] = ["Use an IANA time zone id, for example Europe/Oslo."];
        if (from.HasValue != to.HasValue) errors["from"] = ["Give both from and to, or neither."];
        else if (from >= to) errors["to"] = ["Use a to after from."];
        if (maximum == 0) errors["bucket"] = ["Use hour, day or week."];
        else if (errors.Count == 0 && from is { } periodStart && to is { } periodEnd)
        {
            var zoneForCount = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
            count = LocalBuckets.Between(TimeZoneInfo.ConvertTime(periodStart, zoneForCount).DateTime,
                TimeZoneInfo.ConvertTime(periodEnd, zoneForCount).DateTime, bucket, zoneForCount, maximum + 1).Count;
            if (count > maximum) errors["to"] = [$"Use at most {maximum} buckets for {bucket}."];
        }
        else if (count < 1 || count > maximum) errors["count"] = [$"Use 1 to {maximum} buckets for {bucket}."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        // Oldest first: the previous period's buckets, then the current period's, the last holding now (or `to`).
        var lastLocal = to is { } end
            ? LocalBuckets.Between(TimeZoneInfo.ConvertTime(from!.Value, zone).DateTime, TimeZoneInfo.ConvertTime(end, zone).DateTime, bucket, zone, count)[^1]
            : TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var starts = LocalBuckets.Starts(lastLocal, bucket, count * 2, zone);
        var fromUtc = LocalBuckets.ToUtc(starts[0], zone);
        var toUtc = LocalBuckets.ToUtc(LocalBuckets.Next(starts[^1], bucket), zone);
        var rows = await FacilityActivityCache.GetOrComputeAsync(cache, configuration,
            $"series:{facilityId:N}:{bucket}:{timeZone}:{fromUtc.Ticks}:{toUtc.Ticks}", toUtc <= now.UtcDateTime,
            token => storage.Database.IsNpgsql()
                ? SeriesSqlAsync(storage, facilityId, bucket, timeZone, fromUtc, toUtc, token)
                : SeriesInMemoryAsync(storage, facilityId, bucket, zone, fromUtc, toUtc, token),
            cancellationToken);
        var byStart = rows.ToDictionary(row => row.LocalStart);
        var buckets = starts.Select(start => byStart.TryGetValue(start, out var row)
                ? new FacilityActivityBucketDTO(LocalBuckets.ToUtc(start, zone), (int)row.Riders, (int)row.Sessions, row.DistanceMetres, row.RideTime)
                : new FacilityActivityBucketDTO(LocalBuckets.ToUtc(start, zone), 0, 0, 0, TimeSpan.Zero))
            .ToList();

        var activeSince = (now - ActivityEndpoints.ActiveWindow).UtcDateTime;
        var atFacility = storage.Set<RidingSession>().AsNoTracking().Where(session => session.FacilityId == facilityId);
        var activeNow = await atFacility.Where(session => session.TimeEnd >= activeSince)
            .Select(session => session.StatsProfileUserId ?? session.TransponderId).Distinct().CountAsync(cancellationToken);
        var lastPassing = await atFacility.MaxAsync(session => (DateTime?)session.TimeEnd, cancellationToken);

        return TypedResults.Ok(new FacilityActivitySeriesDTO(facilityId, bucket, timeZone,
            buckets.Skip(count).ToList(), buckets.Take(count).ToList(), activeNow,
            lastPassing is { } last ? new DateTimeOffset(DateTime.SpecifyKind(last, DateTimeKind.Utc)) : null,
            ActivityEndpoints.ActiveWindow, now));
    }

    private static async Task<Results<Ok<FacilityActivityHeatmapDTO>, ValidationProblem, ForbidHttpResult>> GetHeatmap(
        Guid facilityId, HttpContext http, ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage,
        HybridCache cache, IConfiguration configuration,
        CancellationToken cancellationToken, int? weeks = null, string timeZone = FacilityTimeZone.Default,
        string? bucket = null, int? count = null, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await MayReadAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        var errors = new Dictionary<string, string[]>();
        if (!FacilityTimeZone.IsValid(timeZone)) errors["timeZone"] = ["Use an IANA time zone id, for example Europe/Oslo."];
        if (from.HasValue != to.HasValue) errors["from"] = ["Give both from and to, or neither."];
        else if (from >= to) errors["to"] = ["Use a to after from."];
        else if (to - from > MaximumHeatmapPeriod) errors["to"] = [$"Use at most {MaximumHeatmapPeriod.TotalDays:0} days."];
        else if (from is null && bucket is not null)
        {
            var maximum = FacilityActivityBuckets.MaximumCount(bucket);
            if (maximum == 0) errors["bucket"] = ["Use hour, day or week."];
            else if (count is not { } buckets || buckets < 1 || buckets > maximum) errors["count"] = [$"Use 1 to {maximum} buckets for {bucket}."];
        }
        else if (from is null && (weeks ?? 8) is < 1 or > MaximumHeatmapWeeks) errors["weeks"] = [$"Use 1 to {MaximumHeatmapWeeks} weeks."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var nowLocal = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        DateTime fromLocal, toLocal;
        if (from is { } start && to is { } end)
        {
            // The given period, up to now: hours not reached yet have no riders to average.
            fromLocal = LocalBuckets.Floor(TimeZoneInfo.ConvertTime(start, zone).DateTime, FacilityActivityBuckets.Hour);
            toLocal = TimeZoneInfo.ConvertTime(end < now ? end : now, zone).DateTime;
        }
        else if (bucket is not null)
        {
            // The activity series' period: its first bucket up to now.
            fromLocal = LocalBuckets.Starts(nowLocal, bucket, count!.Value, zone)[0];
            toLocal = nowLocal;
        }
        else
        {
            // Whole local days: the weeks up to today's local midnight, so every weekday counts the same number of times.
            toLocal = nowLocal.Date;
            fromLocal = toLocal.AddDays(-7 * (weeks ?? 8));
        }
        if (toLocal < fromLocal) toLocal = fromLocal;
        var (fromUtc, toUtc) = (LocalBuckets.ToUtc(fromLocal, zone), toLocal == nowLocal ? now.UtcDateTime : LocalBuckets.ToUtc(toLocal, zone));
        // A period running up to now is keyed without its end, so it is reused while the short window lasts.
        var closed = toUtc < now.UtcDateTime;
        var cells = await HeatmapRowsAsync(storage, cache, configuration, facilityId, timeZone, zone,
            fromUtc, toUtc, fromLocal, toLocal, closed, cancellationToken);

        // Each cell's average divides by how often its local weekday and hour falls in the period (whole weeks: weeks).
        var occurrences = LocalBuckets.HourOccurrences(fromLocal, toLocal, zone);
        var wholeWeeks = from is null && bucket is null;
        return TypedResults.Ok(new FacilityActivityHeatmapDTO(facilityId, timeZone,
            wholeWeeks ? weeks ?? 8 : (int)((toLocal - fromLocal).TotalDays / 7),
            new DateTimeOffset(DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc)), new DateTimeOffset(DateTime.SpecifyKind(toUtc, DateTimeKind.Utc)),
            cells.OrderBy(cell => cell.DayOfWeek).ThenBy(cell => cell.Hour)
                .Select(cell => new FacilityActivityHeatmapCellDTO(cell.DayOfWeek, cell.Hour,
                    (double)cell.RiderHours / (wholeWeeks ? weeks ?? 8 : Math.Max(1, occurrences.GetValueOrDefault((cell.DayOfWeek, cell.Hour))))))
                .ToList()));
    }

    /// <summary>
    /// Rider-hours per local ISO weekday and hour from <paramref name="fromLocal"/> up to <paramref name="toLocal"/>,
    /// reused through <see cref="FacilityActivityCache"/>. Shared by the admin heatmap and the public busy hours
    /// (api/statistics-public-patterns-contract.md), so the same period is grouped once for both.
    /// </summary>
    internal static Task<List<HeatmapRow>> HeatmapRowsAsync(StatisticsDbContext storage, HybridCache cache, IConfiguration configuration,
        Guid facilityId, string timeZone, TimeZoneInfo zone, DateTime fromUtc, DateTime toUtc, DateTime fromLocal, DateTime toLocal,
        bool closed, CancellationToken cancellationToken) =>
        FacilityActivityCache.GetOrComputeAsync(cache, configuration,
            $"heatmap:{facilityId:N}:{timeZone}:{fromUtc.Ticks}:{(closed ? toUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) : "now")}", closed,
            token => storage.Database.IsNpgsql()
                ? HeatmapSqlAsync(storage, facilityId, timeZone, fromUtc, toUtc, fromLocal, toLocal, token)
                : HeatmapInMemoryAsync(storage, facilityId, zone, fromUtc, toUtc, fromLocal, toLocal, token),
            cancellationToken);

    // Sessions count in the local bucket they start in. Riders: the statistics profile, else the (unowned) transponder.
    private static Task<List<BucketRow>> SeriesSqlAsync(StatisticsDbContext storage, Guid facilityId, string bucket,
        string timeZone, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
        storage.Database.SqlQuery<BucketRow>($"""
            SELECT date_trunc({bucket}, s.time_start AT TIME ZONE {timeZone}) AS local_start,
                   count(DISTINCT coalesce(s.stats_profile_user_id, s.transponder_id)) AS riders,
                   count(*) AS sessions,
                   coalesce(sum(s.distance_metres), 0) AS distance_metres,
                   coalesce(sum(s.moving_time), interval '0') AS ride_time
            FROM statistics.riding_session s
            WHERE s.facility_id = {facilityId} AND s.time_end >= {fromUtc} AND s.time_end < {toUtc + LongestSession}
              AND s.time_start >= {fromUtc} AND s.time_start < {toUtc}
            GROUP BY 1
            """).ToListAsync(cancellationToken);

    private static async Task<List<BucketRow>> SeriesInMemoryAsync(StatisticsDbContext storage, Guid facilityId,
        string bucket, TimeZoneInfo zone, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
    {
        var sessions = await storage.Set<RidingSession>().AsNoTracking()
            .Where(session => session.FacilityId == facilityId && session.TimeEnd >= fromUtc && session.TimeEnd < toUtc + LongestSession
                && session.TimeStart >= fromUtc && session.TimeStart < toUtc)
            .Select(session => new { session.TimeStart, Rider = session.StatsProfileUserId ?? session.TransponderId, session.DistanceMetres, session.MovingTime })
            .ToListAsync(cancellationToken);
        return sessions
            .GroupBy(session => LocalBuckets.Floor(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(session.TimeStart, DateTimeKind.Utc), zone), bucket))
            .Select(group => new BucketRow
            {
                LocalStart = group.Key,
                Riders = group.Select(session => session.Rider).Distinct().Count(),
                Sessions = group.Count(),
                DistanceMetres = group.Sum(session => session.DistanceMetres),
                RideTime = TimeSpan.FromTicks(group.Sum(session => session.MovingTime.Ticks))
            })
            .ToList();
    }

    // A rider is on track in every local hour their session overlaps; each rider counts once per hour.
    private static Task<List<HeatmapRow>> HeatmapSqlAsync(StatisticsDbContext storage, Guid facilityId, string timeZone,
        DateTime fromUtc, DateTime toUtc, DateTime fromLocal, DateTime toLocal, CancellationToken cancellationToken) =>
        storage.Database.SqlQuery<HeatmapRow>($"""
            WITH s AS (
                SELECT coalesce(stats_profile_user_id, transponder_id) AS rider,
                       time_start AT TIME ZONE {timeZone} AS local_start,
                       time_end AT TIME ZONE {timeZone} AS local_end
                FROM statistics.riding_session
                WHERE facility_id = {facilityId} AND time_end >= {fromUtc} AND time_end < {toUtc + LongestSession} AND time_start < {toUtc}
            ), h AS (
                SELECT DISTINCT s.rider, g.hour_start
                FROM s CROSS JOIN LATERAL generate_series(date_trunc('hour', s.local_start), s.local_end, interval '1 hour') AS g(hour_start)
            )
            SELECT extract(isodow FROM h.hour_start)::int AS day_of_week,
                   extract(hour FROM h.hour_start)::int AS hour,
                   count(*)::int AS rider_hours
            FROM h
            WHERE h.hour_start >= {LocalTimestamp("from_local", fromLocal)} AND h.hour_start < {LocalTimestamp("to_local", toLocal)}
            GROUP BY 1, 2
            """).ToListAsync(cancellationToken);

    // A local wall-clock time: EF would send a DateTime as timestamptz, which takes only UTC values.
    private static NpgsqlParameter LocalTimestamp(string name, DateTime local) =>
        new(name, NpgsqlDbType.Timestamp) { Value = DateTime.SpecifyKind(local, DateTimeKind.Unspecified) };

    private static async Task<List<HeatmapRow>> HeatmapInMemoryAsync(StatisticsDbContext storage, Guid facilityId,
        TimeZoneInfo zone, DateTime fromUtc, DateTime toUtc, DateTime fromLocal, DateTime toLocal, CancellationToken cancellationToken)
    {
        var sessions = await storage.Set<RidingSession>().AsNoTracking()
            .Where(session => session.FacilityId == facilityId && session.TimeEnd >= fromUtc && session.TimeEnd < toUtc + LongestSession && session.TimeStart < toUtc)
            .Select(session => new { Rider = session.StatsProfileUserId ?? session.TransponderId, session.TimeStart, session.TimeEnd })
            .ToListAsync(cancellationToken);
        var hours = new HashSet<(Guid Rider, DateTime Hour)>();
        foreach (var session in sessions)
        {
            var start = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(session.TimeStart, DateTimeKind.Utc), zone);
            var end = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(session.TimeEnd, DateTimeKind.Utc), zone);
            for (var hour = LocalBuckets.Floor(start, FacilityActivityBuckets.Hour); hour <= end; hour = hour.AddHours(1))
                if (hour >= fromLocal && hour < toLocal) hours.Add((session.Rider, hour));
        }
        return hours
            .GroupBy(entry => (Day: entry.Hour.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)entry.Hour.DayOfWeek, entry.Hour.Hour))
            .Select(group => new HeatmapRow { DayOfWeek = group.Key.Day, Hour = group.Key.Hour, RiderHours = group.Count() })
            .ToList();
    }

    // SqlQuery maps snake_case columns (the context's naming convention) to these properties. Flat classes with
    // setters: the module cache serializer stores them.
    internal sealed class BucketRow
    {
        public DateTime LocalStart { get; set; }
        public long Riders { get; set; }
        public long Sessions { get; set; }
        public double DistanceMetres { get; set; }
        public TimeSpan RideTime { get; set; }
    }

    internal sealed class HeatmapRow
    {
        public int DayOfWeek { get; set; }
        public int Hour { get; set; }
        public int RiderHours { get; set; }
    }
}

/// <summary>Local bucket starts in a facility's time zone, matching PostgreSQL's <c>date_trunc</c> (weeks start on Monday).</summary>
internal static class LocalBuckets
{
    internal static DateTime Floor(DateTime local, string bucket) => bucket switch
    {
        FacilityActivityBuckets.Hour => new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0, DateTimeKind.Unspecified),
        FacilityActivityBuckets.Week => DateTime.SpecifyKind(local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7)), DateTimeKind.Unspecified),
        _ => DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified)
    };

    /// <summary>
    /// The <paramref name="count"/> local bucket starts ending with the one holding <paramref name="nowLocal"/>, oldest
    /// first. Hours skipped by a daylight saving change are left out; a repeated hour is one bucket, as in PostgreSQL.
    /// </summary>
    internal static List<DateTime> Starts(DateTime nowLocal, string bucket, int count, TimeZoneInfo zone)
    {
        var starts = new List<DateTime>(count);
        var current = Floor(nowLocal, bucket);
        while (starts.Count < count)
        {
            if (bucket != FacilityActivityBuckets.Hour || !zone.IsInvalidTime(current)) starts.Add(current);
            current = bucket switch
            {
                FacilityActivityBuckets.Hour => current.AddHours(-1),
                FacilityActivityBuckets.Week => current.AddDays(-7),
                _ => current.AddDays(-1)
            };
        }
        starts.Reverse();
        return starts;
    }

    /// <summary>The next bucket start after <paramref name="start"/>.</summary>
    internal static DateTime Next(DateTime start, string bucket) => bucket switch
    {
        FacilityActivityBuckets.Hour => start.AddHours(1),
        FacilityActivityBuckets.Week => start.AddDays(7),
        _ => start.AddDays(1)
    };

    /// <summary>
    /// The local bucket starts from the one holding <paramref name="fromLocal"/> while before <paramref name="toLocal"/>
    /// (exclusive), oldest first, at most <paramref name="limit"/>; skipped hours left out as in <see cref="Starts"/>.
    /// </summary>
    internal static List<DateTime> Between(DateTime fromLocal, DateTime toLocal, string bucket, TimeZoneInfo zone, int limit)
    {
        var starts = new List<DateTime>();
        for (var current = Floor(fromLocal, bucket); current < toLocal && starts.Count < limit; current = Next(current, bucket))
            if (bucket != FacilityActivityBuckets.Hour || !zone.IsInvalidTime(current)) starts.Add(current);
        if (starts.Count == 0) starts.Add(Floor(fromLocal, bucket));
        return starts;
    }

    /// <summary>How many times each local ISO weekday (1 = Monday) and hour starts from <paramref name="fromLocal"/> up to <paramref name="toLocal"/>.</summary>
    internal static Dictionary<(int Day, int Hour), int> HourOccurrences(DateTime fromLocal, DateTime toLocal, TimeZoneInfo zone)
    {
        var occurrences = new Dictionary<(int, int), int>();
        for (var hour = Floor(fromLocal, FacilityActivityBuckets.Hour); hour < toLocal; hour = hour.AddHours(1))
        {
            if (zone.IsInvalidTime(hour)) continue;
            var key = (hour.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)hour.DayOfWeek, hour.Hour);
            occurrences[key] = occurrences.GetValueOrDefault(key) + 1;
        }
        return occurrences;
    }

    /// <summary>The UTC instant a local time starts: the earlier one when it repeats, the first valid one after a gap.</summary>
    internal static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
    }
}

/// <summary>
/// Reuse of the facility activity series and heatmap rows (api/statistics-facility-activity-contract.md, Caching).
/// A period running up to now is reused for <see cref="LiveSecondsSetting"/> (default 60 s); a period wholly in the
/// past for <see cref="PastSecondsSetting"/> (default 1 h). Nothing evicts them: after a recompute, a replay or an
/// agent's backlog the rows may be that old. 0 disables reuse.
/// </summary>
internal static class FacilityActivityCache
{
    internal const string LiveSecondsSetting = "Statistics:FacilityActivityCacheSeconds";
    internal const string PastSecondsSetting = "Statistics:FacilityActivityPastCacheSeconds";
    private const int DefaultLiveSeconds = 60;
    private const int DefaultPastSeconds = 3600;

    internal static async Task<List<T>> GetOrComputeAsync<T>(HybridCache cache, IConfiguration configuration, string key,
        bool past, Func<CancellationToken, Task<List<T>>> compute, CancellationToken cancellationToken)
    {
        var seconds = past ? configuration.GetValue(PastSecondsSetting, DefaultPastSeconds) : configuration.GetValue(LiveSecondsSetting, DefaultLiveSeconds);
        if (seconds <= 0) return await compute(cancellationToken);
        return await cache.GetOrCreateAsync(
            $"velotime:statistics:facility-activity:v1:{key}",
            token => new ValueTask<List<T>>(compute(token)),
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromSeconds(seconds),
                LocalCacheExpiration = TimeSpan.FromSeconds(Math.Min(seconds, 60))
            },
            cancellationToken: cancellationToken);
    }
}
