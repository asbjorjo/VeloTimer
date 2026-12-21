using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A rider's results against the atmospheric conditions they were set in (docs/atmospheric-conditions-plan.md, phase 3):
/// the conditions during a session, and an item's results against air density with a conditions-adjusted time. Read from
/// Statistics' hourly copy (<see cref="FacilityConditionsHour"/>), joined by facility and hour. Results themselves never
/// change, and Hall of Fame stays on raw times. The <c>/me</c> routes read the token's rider; the <c>/riders/{riderId}</c>
/// routes serve the rider themself or a coach with <c>rider.view</c> on them, like the session routes.
/// </summary>
internal static class RiderConditionsEndpoints
{
    internal const int DefaultAnalysisSessions = 200;
    internal const int MaxAnalysisSessions = 500;
    /// <summary>Width of a density band, kg/m³ (about 0.8 % of sea-level density, roughly 0.3 % in speed).</summary>
    internal const double BandWidth = 0.01;
    /// <summary>The window of a facility's reference density for a session (as Today's 30-day mean).</summary>
    internal static readonly TimeSpan ReferenceWindow = TimeSpan.FromDays(30);
    /// <summary>Hours with a density the reference needs.</summary>
    internal const int ReferenceMinimumHours = 24;

    internal static void MapRiderConditionsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapGet("/sessions/{id:guid}/conditions", Session).WithName("GetOwnRidingSessionConditions")
            .WithSummary("Get the atmospheric conditions during one of the signed-in rider's sessions (404 when none were recorded)")
            .Produces<RiderSessionConditionsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        me.MapGet("/items/{statisticsItemId:guid}/conditions", Analysis).WithName("GetOwnItemConditionsAnalysis")
            .WithSummary($"Get the signed-in rider's best result per session for a statistics item against air density, with conditions-adjusted times (latest sessions, at most {MaxAnalysisSessions}); from/to keep sessions overlapping that range")
            .Produces<RiderConditionsAnalysisDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);

        // The MCP server reads riders, the caller included, through these routes with mcp:read personal tokens
        // (docs/mcp-server-plan.md); every route here is a GET.
        var rider = endpoints.MapGroup("/riders/{riderId:guid}").RequireAuthorization()
            .AllowPersonalToken(PersonalTokenScopes.McpRead).WithTags(["RiderSessions"]);
        rider.MapGet("/riding-sessions/{id:guid}/conditions", RiderSession).WithName("GetRiderRidingSessionConditions")
            .WithSummary("Get the atmospheric conditions during one of a rider's sessions (the rider themself or their coach)")
            .Produces<RiderSessionConditionsDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        rider.MapGet("/items/{statisticsItemId:guid}/conditions", RiderAnalysis).WithName("GetRiderItemConditionsAnalysis")
            .WithSummary($"Get a rider's best result per session for a statistics item against air density, with conditions-adjusted times (latest sessions, at most {MaxAnalysisSessions}); from/to keep sessions overlapping that range (the rider themself or their coach)")
            .Produces<RiderConditionsAnalysisDTO>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<Ok<RiderSessionConditionsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> Session(
        Guid id, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate, CancellationToken cancellationToken) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await SessionOf(rider, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionConditionsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> RiderSession(
        Guid riderId, Guid id, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access, StatisticsDbContext storage,
        FacilityGate gate, CancellationToken cancellationToken) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await SessionOf(riderId, await gate.ScopeAsync(cancellationToken), id, http, storage, cancellationToken)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderConditionsAnalysisDTO>, ProblemHttpResult, ForbidHttpResult>> Analysis(
        Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage, FacilityGate gate,
        TimeProvider clock, CancellationToken cancellationToken, int limit = DefaultAnalysisSessions, DateTimeOffset? from = null,
        DateTimeOffset? to = null) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await AnalysisOf(rider, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, clock, cancellationToken, limit, from, to)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderConditionsAnalysisDTO>, ProblemHttpResult, ForbidHttpResult>> RiderAnalysis(
        Guid riderId, Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access,
        StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, CancellationToken cancellationToken,
        int limit = DefaultAnalysisSessions, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await AnalysisOf(riderId, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, clock, cancellationToken, limit, from, to)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderSessionConditionsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> SessionOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();

        var first = Hour(session.TimeStart);
        var hours = await storage.Set<FacilityConditionsHour>().AsNoTracking()
            .Where(h => h.FacilityId == session.FacilityId && h.HourStart >= first && h.HourStart <= session.TimeEnd)
            .OrderBy(h => h.HourStart)
            .ToListAsync(cancellationToken);
        if (hours.Count == 0) return TypedResults.NotFound();

        var referenceFrom = session.TimeEnd - ReferenceWindow;
        var reference = await storage.Set<FacilityConditionsHour>().AsNoTracking()
            .Where(h => h.FacilityId == session.FacilityId && h.HourStart >= referenceFrom && h.HourStart <= session.TimeEnd
                && h.AirDensity != null)
            .GroupBy(h => h.FacilityId)
            .Select(g => new { Count = g.Count(), Mean = g.Average(h => h.AirDensity!.Value) })
            .SingleOrDefaultAsync(cancellationToken);

        var densities = hours.Where(h => h.AirDensity is not null).Select(h => h.AirDensity!.Value).ToList();
        var last = hours[^1];
        return TypedResults.Ok(new RiderSessionConditionsDTO(session.Id, session.FacilityId, last.Environment, hours.Count,
            densities.Count > 0 ? densities.Average() : null,
            densities.Count > 0 ? densities.Min() : null,
            densities.Count > 0 ? densities.Max() : null,
            hours.Any(h => h.AirDensity is not null && h.AirDensityEstimated),
            densities.Count > 0 && reference is { Count: >= ReferenceMinimumHours } ? reference.Mean : null,
            Mean(hours, h => h.Pressure), Mean(hours, h => h.Temperature), Mean(hours, h => h.RelativeHumidity),
            last.TemperatureSource, Mean(hours, h => h.OutsideTemperature), Mean(hours, h => h.OutsideRelativeHumidity)));
    }

    private static async Task<Results<Ok<RiderConditionsAnalysisDTO>, ProblemHttpResult, ForbidHttpResult>> AnalysisOf(
        Guid rider, FacilityScope scope, Guid statisticsItemId, HttpContext http, StatisticsDbContext storage, TimeProvider clock,
        CancellationToken cancellationToken, int limit, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (statisticsItemId == Guid.Empty || limit is < 1 or > MaxAnalysisSessions || from >= to)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Use a nonempty statistics item ID, a limit of 1-{MaxAnalysisSessions} and from before to.");
        http.Response.Headers.CacheControl = "no-store";

        // The best valid result of each session, as the session trend reads it.
        var bests = (await storage.Set<StatisticsEntry>().AsNoTracking()
                .Where(e => e.StatsProfileUserId == rider && e.IsValid && e.StatisticsItem.Id == statisticsItemId)
                .Join(RiderSessionEndpoints.Owned(storage, rider, scope).Overlapping(from, to), e => e.SessionId, s => s.Id,
                    (e, s) => new { e.SessionId, s.FacilityId, s.TimeStart, e.Id, e.TimeEnd, e.Duration, e.Speed })
                .GroupBy(e => new { e.SessionId, e.FacilityId, e.TimeStart })
                .Select(g => g.OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id).First())
                .ToListAsync(cancellationToken))
            .OrderByDescending(b => b.TimeStart).ThenByDescending(b => b.SessionId).Take(limit).ToList();
        if (bests.Count == 0)
            return TypedResults.Ok(new RiderConditionsAnalysisDTO(statisticsItemId, 0, 0, [], [], BandWidth));

        var facilityIds = bests.Select(b => b.FacilityId).Distinct().ToList();
        // A result's hour, else the nearest earlier hour of its session (a gap in the conditions at that hour).
        var candidates = bests.ToDictionary(b => b.SessionId, b => SessionHours(b.TimeStart, b.TimeEnd));
        var hourStarts = candidates.Values.SelectMany(c => c).Distinct().ToList();
        var hours = (await storage.Set<FacilityConditionsHour>().AsNoTracking()
                .Where(h => facilityIds.Contains(h.FacilityId) && hourStarts.Contains(h.HourStart) && h.AirDensity != null)
                .ToListAsync(cancellationToken))
            .ToDictionary(h => (h.FacilityId, h.HourStart));

        // Each facility's reference is its mean over the analysed period (at least the last 30 days of it), so the
        // adjusted times compare sessions at one facility, not facilities at different elevations.
        var periodEnd = (to ?? clock.GetUtcNow()).UtcDateTime;
        var earliest = bests.Min(b => b.TimeEnd);
        var periodStart = from is { } start && start.UtcDateTime < earliest ? start.UtcDateTime : earliest;
        if (periodEnd - periodStart < ReferenceWindow) periodStart = periodEnd - ReferenceWindow;
        var references = await storage.Set<FacilityConditionsHour>().AsNoTracking()
            .Where(h => facilityIds.Contains(h.FacilityId) && h.HourStart >= periodStart && h.HourStart <= periodEnd && h.AirDensity != null)
            .GroupBy(h => h.FacilityId)
            .Select(g => new { FacilityId = g.Key, Count = g.Count(), Mean = g.Average(h => h.AirDensity!.Value) })
            .ToDictionaryAsync(r => r.FacilityId, cancellationToken);

        var matched = bests.Select(b => (Best: b, Hour: candidates[b.SessionId]
                .Select(start => hours.GetValueOrDefault((b.FacilityId, start))).FirstOrDefault(h => h is not null)))
            .Where(m => m.Hour is not null).ToList();
        var pointMeans = matched.GroupBy(m => m.Best.FacilityId)
            .ToDictionary(g => g.Key, g => g.Average(m => m.Hour!.AirDensity!.Value));
        var points = matched
            .Select(m =>
            {
                var density = m.Hour!.AirDensity!.Value;
                var reference = references.TryGetValue(m.Best.FacilityId, out var mean) && mean.Count >= ReferenceMinimumHours
                    ? mean.Mean
                    : pointMeans[m.Best.FacilityId];
                return new RiderConditionsPointDTO(m.Best.SessionId, m.Best.Id, m.Best.FacilityId, RiderSessionEndpoints.Utc(m.Best.TimeEnd),
                    m.Best.Duration, m.Best.Speed, density, m.Hour.AirDensityEstimated, m.Hour.Pressure, m.Hour.Temperature, reference,
                    Adjusted(m.Best.Duration, density, reference));
            })
            .OrderBy(p => p.TimeEnd).ThenBy(p => p.SessionId)
            .ToList();
        var bands = points.GroupBy(p => Band(p.AirDensity))
            .Select(g =>
            {
                var best = g.OrderBy(p => p.Duration).ThenBy(p => p.TimeEnd).First();
                return new RiderConditionsBandDTO(g.Key, Math.Round(g.Key + BandWidth, 3), g.Count(), best.Duration, best.SessionId);
            })
            .OrderByDescending(b => b.AirDensityFrom)
            .ToList();
        return TypedResults.Ok(new RiderConditionsAnalysisDTO(statisticsItemId, bests.Count, bests.Count - points.Count, points, bands, BandWidth));
    }

    /// <summary>How many earlier hours of the session stand in when a result's own hour has no conditions.</summary>
    internal const int FallbackHours = 6;

    /// <summary>The hour a result ended in, then the session's earlier hours, newest first.</summary>
    internal static IReadOnlyList<DateTime> SessionHours(DateTime sessionStart, DateTime resultEnd)
    {
        var first = Hour(sessionStart);
        var hour = Hour(resultEnd);
        var result = new List<DateTime>();
        for (var i = 0; i <= FallbackHours && hour >= first; i++, hour = hour.AddHours(-1)) result.Add(hour);
        if (result.Count == 0) result.Add(Hour(resultEnd));
        return result;
    }

    /// <summary>
    /// The time at <paramref name="reference"/> density: with steady power and speed set by air drag, speed goes with
    /// ρ^(-1/3) (docs/atmospheric-conditions-plan.md, "Why air density matters"), so time goes with ρ^(1/3).
    /// </summary>
    internal static TimeSpan Adjusted(TimeSpan duration, double density, double reference) =>
        density > 0 && reference > 0 ? TimeSpan.FromTicks((long)Math.Round(duration.Ticks * Math.Cbrt(reference / density))) : duration;

    internal static double Band(double density) => Math.Round(Math.Floor(density / BandWidth + 1e-9) * BandWidth, 3);

    private static double? Mean(IReadOnlyList<FacilityConditionsHour> hours, Func<FacilityConditionsHour, double?> value)
    {
        var known = hours.Select(value).Where(v => v is not null).Select(v => v!.Value).ToList();
        return known.Count > 0 ? known.Average() : null;
    }

    private static DateTime Hour(DateTime time) => new(time.Year, time.Month, time.Day, time.Hour, 0, 0, DateTimeKind.Utc);
}
