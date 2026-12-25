using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A rider's riding per day, week or month (docs/rider-overview-plan.md) for the My riding overview: the signed-in
/// rider's own (<c>/me/activity</c>) or, read-only, a coached rider's (<c>/riders/{riderId}/activity</c>). The read
/// walks <c>ix_riding_session_owner_time</c> for the range and buckets the few rows in memory, because buckets follow
/// a local calendar (time zone and daylight saving) and a rider has at most a few sessions a day.
/// </summary>
internal static class RiderActivityEndpoints
{
    internal static void MapRiderActivityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/me/activity", Get).RequireAuthorization().WithTags(["RiderSessions"]).WithName("GetOwnActivity")
            .WithSummary($"Get the signed-in rider's sessions, distance and time per day, week (from Monday) or month in a time zone (at most {RiderActivityBuckets.MaxBuckets} buckets)")
            .Produces<RiderActivitySeriesDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        endpoints.MapGet("/riders/{riderId:guid}/activity", GetRider).RequireAuthorization().WithTags(["RiderSessions"]).WithName("GetRiderActivity")
            .WithSummary("Get a rider's sessions, distance and time per day, week or month (the rider themself or their coach)")
            .Produces<RiderActivitySeriesDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<Ok<RiderActivitySeriesDTO>, ProblemHttpResult, ForbidHttpResult>> Get(
        ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken,
        DateTimeOffset from, DateTimeOffset? to = null, string bucket = RiderActivityBuckets.Week, string timeZone = "UTC") =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await SeriesOf(rider, http, storage, gate, from, to, bucket, timeZone, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderActivitySeriesDTO>, ProblemHttpResult, ForbidHttpResult>> GetRider(
        Guid riderId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, CancellationToken cancellationToken,
        DateTimeOffset from, DateTimeOffset? to = null, string bucket = RiderActivityBuckets.Week, string timeZone = "UTC") =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await SeriesOf(riderId, http, storage, gate, from, to, bucket, timeZone, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderActivitySeriesDTO>, ProblemHttpResult, ForbidHttpResult>> SeriesOf(
        Guid rider, HttpContext http, StatisticsDbContext storage, FacilityGate gate,
        DateTimeOffset from, DateTimeOffset? to, string bucket, string timeZone, CancellationToken cancellationToken)
    {
        var end = to ?? (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        if (bucket is not (RiderActivityBuckets.Day or RiderActivityBuckets.Week or RiderActivityBuckets.Month)
            || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone) || from >= end)
            return Invalid();
        var buckets = Calendar(from, end, bucket, zone);
        if (buckets is null) return Invalid();
        http.Response.Headers.CacheControl = "no-store";

        var first = buckets[0].Start.UtcDateTime;
        var last = buckets[^1].End.UtcDateTime;
        var sessions = await storage.Set<RidingSession>().AsNoTracking()
            .Where(s => s.StatsProfileUserId == rider && s.TimeStart >= first && s.TimeStart < last)
            .WithOwnResult(storage)
            .Visible(await gate.ScopeAsync(cancellationToken))
            .Select(s => new RidingSession
            {
                Id = s.Id, StatsProfileUserId = s.StatsProfileUserId, TimeStart = s.TimeStart, TimeEnd = s.TimeEnd, OwnedUntil = s.OwnedUntil,
                DistanceMetres = s.DistanceMetres, MovingTime = s.MovingTime
            })
            .ToListAsync(cancellationToken);
        await OwnedSessions.ClipAsync(storage, sessions, cancellationToken);
        var starts = buckets.Select(b => b.Start.UtcDateTime).ToArray();
        var totals = new (int Sessions, double Distance, TimeSpan Moving, TimeSpan OnTrack)[buckets.Count];
        foreach (var session in sessions)
        {
            var index = Array.BinarySearch(starts, DateTime.SpecifyKind(session.TimeStart, DateTimeKind.Utc));
            if (index < 0) index = ~index - 1;
            var total = totals[index];
            totals[index] = (total.Sessions + 1, total.Distance + session.DistanceMetres, total.Moving + session.MovingTime,
                total.OnTrack + (session.TimeEnd - session.TimeStart));
        }

        return TypedResults.Ok(new RiderActivitySeriesDTO(bucket, timeZone, buckets.Select((b, i) => new RiderActivityBucketDTO(
            b.Start, b.End, totals[i].Sessions, totals[i].Distance, totals[i].Moving, totals[i].OnTrack)).ToList()));
    }

    private static ProblemHttpResult Invalid() => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
        detail: $"Use bucket day, week or month, a known IANA time zone, from before to, and at most {RiderActivityBuckets.MaxBuckets} buckets.");

    /// <summary>
    /// The local calendar buckets from the one holding <paramref name="from"/> to the one holding the instant before
    /// <paramref name="to"/>, as UTC instants, or null when there are more than <see cref="RiderActivityBuckets.MaxBuckets"/>.
    /// </summary>
    internal static List<(DateTimeOffset Start, DateTimeOffset End)>? Calendar(DateTimeOffset from, DateTimeOffset to, string bucket, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(from, zone).DateTime.Date;
        local = bucket switch
        {
            RiderActivityBuckets.Week => local.AddDays(-(((int)local.DayOfWeek + 6) % 7)),
            RiderActivityBuckets.Month => new DateTime(local.Year, local.Month, 1),
            _ => local,
        };
        var result = new List<(DateTimeOffset, DateTimeOffset)>();
        var start = Instant(local, zone);
        while (start < to)
        {
            if (result.Count == RiderActivityBuckets.MaxBuckets) return null;
            local = bucket switch
            {
                RiderActivityBuckets.Week => local.AddDays(7),
                RiderActivityBuckets.Month => local.AddMonths(1),
                _ => local.AddDays(1),
            };
            var next = Instant(local, zone);
            result.Add((start, next));
            start = next;
        }
        return result;
    }

    /// <summary>A local midnight as a UTC instant: a midnight in a daylight saving gap moves to the first valid time
    /// after it, an ambiguous one takes the earlier instant (as WebUI's <c>IanaTimeZones.StartOfDay</c>).</summary>
    internal static DateTimeOffset Instant(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 60) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
