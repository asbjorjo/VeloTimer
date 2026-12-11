using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class ActivityEndpoints
{
    /// <summary>A rider counts as on track when their latest passing is this recent.</summary>
    internal static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(2);

    internal static void MapActivityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/activity", GetActivity)
            .AllowAnonymous()
            .WithName("GetActivitySummary")
            .WithSummary("Count public riding sessions, riders and distance in a time range, and riders on track now; distance is in metres")
            .ProducesProblem(400).ProducesProblem(402);
    }

    private static async Task<Results<Ok<ActivitySummaryDTO>, ProblemHttpResult>> GetActivity(
        HttpContext http, StatisticsDbContext storage, FacilityGate gate, OfficialStartGate official, HybridCache cache, IConfiguration configuration,
        CancellationToken cancellationToken,
        DateTimeOffset from, DateTimeOffset? to = null, Guid? facilityId = null, string? sport = null)
    {
        if (!SportFilter.TryParse(sport, out var selected)) return SportFilter.UnknownSport();
        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var end = to ?? now;
        if (facilityId == Guid.Empty || from >= end || end - from > TimeSpan.FromDays(31))
            return TypedResults.Problem(detail: "Provide a nonempty facility ID and a time range of at most 31 days with from before to.", statusCode: 400);

        var start = from.UtcDateTime;
        var stop = end.UtcDateTime;
        var activeSince = (now - ActiveWindow).UtcDateTime;
        var sessions = storage.Set<RidingSession>().AsNoTracking()
            .Where(session => session.TimeEnd >= start && session.TimeStart < stop)
            .Where(session => session.StatsProfileUserId != null && storage.Set<StatsProfile>()
                .Any(profile => profile.UserId == session.StatsProfileUserId && profile.IsPublic));
        var visible = await gate.ScopeAsync(cancellationToken);
        if (facilityId is { } single && !visible.Allows(single)) return FacilityInactive.Problem();
        if (facilityId.HasValue)
            sessions = sessions.Where(session => session.FacilityId == facilityId.Value);
        // Across facilities, a sport counts the sessions ridden in it (each session records its sport).
        else if (selected is { } only)
            sessions = sessions.Where(session => session.SportType == only);
        sessions = sessions.Visible(visible);
        // Sessions that ended before their facility's opening are unofficial (training and testing).
        var starts = await official.StartsAsync(storage, cancellationToken);
        sessions = starts.Official(sessions);

        if (to is not null) return TypedResults.Ok(await SummarizeAsync(sessions, activeSince, now, cancellationToken));

        // A window running up to now (Today) is polled by every open front page; a short reuse keeps one pass per
        // window and facility scope, not one per viewer. On track now may lag by the reuse window (15 s by default),
        // well inside the two-minute active window. The key carries the visibility, like lap totals.
        var scope = facilityId is { } facility ? facility.ToString("N") : $"all:{visible.Fingerprint}:{selected}";
        var snapshot = await PublicLeaderboardCache.GetOrComputeLiveAsync(cache, configuration,
            $"activity:{scope}:{from.UtcTicks}{starts.Fingerprint}",
            async token => ActivitySnapshot.From(await SummarizeAsync(sessions, activeSince, now, token)), cancellationToken);
        return TypedResults.Ok(snapshot.ToDto());
    }

    private static async Task<ActivitySummaryDTO> SummarizeAsync(IQueryable<RidingSession> sessions, DateTime activeSince,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var rows = await sessions
            .Select(session => new { session.StatsProfileUserId, session.TimeEnd, session.DistanceMetres })
            .ToListAsync(cancellationToken);
        return new ActivitySummaryDTO(
            rows.Count,
            rows.Select(row => row.StatsProfileUserId).Distinct().Count(),
            rows.Where(row => row.TimeEnd >= activeSince).Select(row => row.StatsProfileUserId).Distinct().Count(),
            rows.Sum(row => row.DistanceMetres),
            ActiveWindow,
            now);
    }
}

/// <summary>A cached activity summary: a flat class, because the module cache serializer cannot read positional records.</summary>
internal sealed class ActivitySnapshot
{
    public int Sessions { get; set; }
    public int Riders { get; set; }
    public int ActiveNow { get; set; }
    public double DistanceMetres { get; set; }
    public TimeSpan ActiveWindow { get; set; }
    public DateTimeOffset AsOfUtc { get; set; }

    internal static ActivitySnapshot From(ActivitySummaryDTO summary) => new()
    {
        Sessions = summary.Sessions, Riders = summary.Riders, ActiveNow = summary.ActiveNow,
        DistanceMetres = summary.DistanceMetres, ActiveWindow = summary.ActiveWindow, AsOfUtc = summary.AsOfUtc
    };

    internal ActivitySummaryDTO ToDto() => new(Sessions, Riders, ActiveNow, DistanceMetres, ActiveWindow, AsOfUtc);
}
