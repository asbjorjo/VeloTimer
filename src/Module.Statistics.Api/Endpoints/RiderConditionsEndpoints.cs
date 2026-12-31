using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A rider's results against the atmospheric conditions they were set in (docs/atmospheric-conditions-plan.md, phase 3):
/// the conditions during a session, and an item's results against air density with a conditions-adjusted time. Read from
/// Statistics' hourly copy (<see cref="FacilityConditionsHour"/>), joined by facility and hour. Results themselves never
/// change, and Hall of Fame stays on raw times. Adjusted times normalise to each result's own facility's average by
/// default; <see cref="RiderConditionsReferenceQuery"/> picks another facility, its current conditions, or custom values. The <c>/me</c> routes read the token's rider; the <c>/riders/{riderId}</c>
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
            .WithSummary($"Get the signed-in rider's best result per session for a statistics item against air density, with conditions-adjusted times (latest sessions, at most {MaxAnalysisSessions}); from/to keep sessions overlapping that range; the reference* parameters choose the conditions the adjusted times are normalised to")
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
            .WithSummary($"Get a rider's best result per session for a statistics item against air density, with conditions-adjusted times (latest sessions, at most {MaxAnalysisSessions}); from/to keep sessions overlapping that range; the reference* parameters choose the conditions the adjusted times are normalised to (the rider themself or their coach)")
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
        TimeProvider clock, [AsParameters] RiderConditionsReferenceQuery reference, CancellationToken cancellationToken,
        int limit = DefaultAnalysisSessions, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        RiderSessionEndpoints.Rider(user) is { } rider
            ? await AnalysisOf(rider, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, clock, reference,
                cancellationToken, limit, from, to)
            : TypedResults.Forbid();

    private static async Task<Results<Ok<RiderConditionsAnalysisDTO>, ProblemHttpResult, ForbidHttpResult>> RiderAnalysis(
        Guid riderId, Guid statisticsItemId, ClaimsPrincipal user, HttpContext http, IAccessSnapshotResolver access,
        StatisticsDbContext storage, FacilityGate gate, TimeProvider clock, [AsParameters] RiderConditionsReferenceQuery reference,
        CancellationToken cancellationToken, int limit = DefaultAnalysisSessions, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        await RiderSessionEndpoints.MayViewAsync(riderId, user, access, cancellationToken)
            ? await AnalysisOf(riderId, await gate.ScopeAsync(cancellationToken), statisticsItemId, http, storage, clock, reference,
                cancellationToken, limit, from, to)
            : TypedResults.Forbid();

    internal static async Task<Results<Ok<RiderSessionConditionsDTO>, NotFound, ProblemHttpResult, ForbidHttpResult>> SessionOf(
        Guid rider, FacilityScope scope, Guid id, HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (await RiderSessionEndpoints.Owned(storage, rider, FacilityScope.All).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            is not { } session)
            return TypedResults.NotFound();
        if (!scope.Allows(session.FacilityId)) return FacilityInactive.Problem();
        await OwnedSessions.ClipAsync(storage, [session], cancellationToken);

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
        // The mean temperature is only as good as its weakest hour: one typical value makes it typical.
        var sources = hours.Where(h => h.Temperature is not null).Select(h => h.TemperatureSource).ToList();
        var source = sources.Contains(nameof(ConditionsSourceKind.Typical)) ? nameof(ConditionsSourceKind.Typical) : sources.LastOrDefault();
        return TypedResults.Ok(new RiderSessionConditionsDTO(session.Id, session.FacilityId, last.Environment, hours.Count,
            densities.Count > 0 ? densities.Average() : null,
            densities.Count > 0 ? densities.Min() : null,
            densities.Count > 0 ? densities.Max() : null,
            hours.Any(h => h.AirDensity is not null && h.AirDensityEstimated),
            densities.Count > 0 && reference is { Count: >= ReferenceMinimumHours } ? reference.Mean : null,
            Mean(hours, h => h.Pressure), Mean(hours, h => h.Temperature), Mean(hours, h => h.RelativeHumidity),
            source, Mean(hours, h => h.OutsideTemperature), Mean(hours, h => h.OutsideRelativeHumidity)));
    }

    private static async Task<Results<Ok<RiderConditionsAnalysisDTO>, ProblemHttpResult, ForbidHttpResult>> AnalysisOf(
        Guid rider, FacilityScope scope, Guid statisticsItemId, HttpContext http, StatisticsDbContext storage, TimeProvider clock,
        RiderConditionsReferenceQuery referenceQuery, CancellationToken cancellationToken, int limit, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (statisticsItemId == Guid.Empty || limit is < 1 or > MaxAnalysisSessions || from >= to)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: $"Use a nonempty statistics item ID, a limit of 1-{MaxAnalysisSessions} and from before to.");
        var (custom, referenceError) = referenceQuery.Validate();
        if (referenceError is not null)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: referenceError);
        if (referenceQuery.FacilityId is { } chosen && !scope.Allows(chosen)) return FacilityInactive.Problem();
        http.Response.Headers.CacheControl = "no-store";
        var current = referenceQuery.IsCurrent;
        var conditionsName = custom is not null ? null
            : current ? RiderConditionsReferenceQuery.Current : RiderConditionsReferenceQuery.Average;
        var kind = custom is not null ? "Custom" : referenceQuery.FacilityId is not null ? "Facility" : "Own";

        // The best valid result of each session, as the session trend reads it.
        var bests = (await storage.Set<StatisticsEntry>().AsNoTracking()
                .Where(e => e.StatsProfileUserId == rider && e.IsValid && e.StatisticsItem.Id == statisticsItemId)
                .Join(RiderSessionEndpoints.Owned(storage, rider, scope).Overlapping(from, to), e => e.SessionId, s => s.Id,
                    (e, s) => new { e.SessionId, s.FacilityId, s.TimeStart, e.Id, e.TimeEnd, e.Duration, e.Speed })
                .GroupBy(e => new { e.SessionId, e.FacilityId, e.TimeStart })
                .Select(g => g.OrderBy(e => e.Duration).ThenBy(e => e.TimeEnd).ThenBy(e => e.Id).First())
                .ToListAsync(cancellationToken))
            .OrderByDescending(b => b.TimeStart).ThenByDescending(b => b.SessionId).Take(limit).ToList();

        var facilityIds = bests.Select(b => b.FacilityId).Distinct().ToList();
        // The facilities whose conditions the reference reads: the chosen one, else each result's own.
        List<Guid> referenceFacilities = referenceQuery.FacilityId is { } facility ? [facility] : facilityIds;

        // The analysed period: from `from` or the earliest result, at least 30 days, to `to` or now.
        var now = clock.GetUtcNow().UtcDateTime;
        var periodEnd = (to ?? clock.GetUtcNow()).UtcDateTime;
        var earliest = bests.Count > 0 ? bests.Min(b => b.TimeEnd) : periodEnd;
        var periodStart = from is { } start && start.UtcDateTime < earliest ? start.UtcDateTime : earliest;
        if (periodEnd - periodStart < ReferenceWindow) periodStart = periodEnd - ReferenceWindow;

        // Each facility's reference: its mean over the analysed period (at least the last 30 days of it), so the adjusted
        // times compare sessions at one facility by default, not facilities at different elevations; or its latest hour.
        Dictionary<Guid, RiderConditionsReferenceFacilityDTO> averages = [];
        Dictionary<Guid, FacilityConditionsHour> latest = [];
        if (custom is null && referenceFacilities.Count > 0)
        {
            averages = (await storage.Set<FacilityConditionsHour>().AsNoTracking()
                    .Where(h => referenceFacilities.Contains(h.FacilityId) && h.HourStart >= periodStart && h.HourStart <= periodEnd
                        && h.AirDensity != null)
                    .GroupBy(h => h.FacilityId)
                    .Select(g => new
                    {
                        FacilityId = g.Key, Count = g.Count(), Mean = g.Average(h => h.AirDensity!.Value),
                        Estimated = g.Count(h => h.AirDensityEstimated), Pressure = g.Average(h => h.Pressure),
                        Temperature = g.Average(h => h.Temperature), RelativeHumidity = g.Average(h => h.RelativeHumidity)
                    })
                    .ToListAsync(cancellationToken))
                .Where(r => r.Count >= ReferenceMinimumHours)
                .ToDictionary(r => r.FacilityId, r => new RiderConditionsReferenceFacilityDTO(r.FacilityId,
                    RiderConditionsReferenceQuery.Average, r.Mean, r.Estimated > 0, r.Pressure, r.Temperature, r.RelativeHumidity, null));
            if (current)
            {
                var since = now - CurrentWindow;
                latest = (await storage.Set<FacilityConditionsHour>().AsNoTracking()
                        .Where(h => referenceFacilities.Contains(h.FacilityId) && h.HourStart >= since && h.HourStart <= now
                            && h.AirDensity != null)
                        .ToListAsync(cancellationToken))
                    .GroupBy(h => h.FacilityId)
                    .ToDictionary(g => g.Key, g => g.MaxBy(h => h.HourStart)!);
            }
        }
        if (referenceQuery.FacilityId is { } target && custom is null
            && (current ? !latest.ContainsKey(target) : !averages.ContainsKey(target)))
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: current
                ? "The reference facility has no air density in the last day."
                : $"The reference facility has fewer than {ReferenceMinimumHours} hours of air density in the period.");

        if (bests.Count == 0)
            return TypedResults.Ok(new RiderConditionsAnalysisDTO(statisticsItemId, 0, 0, [], [], BandWidth,
                Describe(kind, conditionsName, referenceQuery.FacilityId, custom, averages, latest, false)));

        // A result's hour, else the nearest earlier hour of its session (a gap in the conditions at that hour).
        var candidates = bests.ToDictionary(b => b.SessionId, b => SessionHours(b.TimeStart, b.TimeEnd));
        var hourStarts = candidates.Values.SelectMany(c => c).Distinct().ToList();
        var hours = (await storage.Set<FacilityConditionsHour>().AsNoTracking()
                .Where(h => facilityIds.Contains(h.FacilityId) && hourStarts.Contains(h.HourStart) && h.AirDensity != null)
                .ToListAsync(cancellationToken))
            .ToDictionary(h => (h.FacilityId, h.HourStart));

        var matched = bests.Select(b => (Best: b, Hour: candidates[b.SessionId]
                .Select(start => hours.GetValueOrDefault((b.FacilityId, start))).FirstOrDefault(h => h is not null)))
            .Where(m => m.Hour is not null).ToList();
        var fallback = false;
        // The conditions used at each reference facility, the one with the most points first.
        var used = custom is not null ? [] : matched.GroupBy(m => referenceQuery.FacilityId ?? m.Best.FacilityId)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g =>
            {
                if (current && latest.TryGetValue(g.Key, out var hour)) return OfHour(hour);
                if (current) fallback = true; // Own facility without a recent hour: its average stands in.
                return averages.TryGetValue(g.Key, out var mean) ? mean : MeanOf(g.Key, g.Select(m => m.Hour!).ToList());
            })
            .ToList();
        var densities = used.ToDictionary(u => u.FacilityId, u => u.AirDensity);
        double ReferenceFor(Guid pointFacility) =>
            custom?.AirDensity ?? densities[referenceQuery.FacilityId ?? pointFacility];
        var points = matched
            .Select(m =>
            {
                var density = m.Hour!.AirDensity!.Value;
                var reference = ReferenceFor(m.Best.FacilityId);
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
        var described = Describe(kind, conditionsName, referenceQuery.FacilityId, custom, averages, latest, fallback);
        if (used.Count > 0) described = described with { Facilities = used };
        if (described.AirDensity is null && points.Select(p => p.ReferenceAirDensity).Distinct().Count() == 1)
            described = described with { AirDensity = points[0].ReferenceAirDensity };
        return TypedResults.Ok(new RiderConditionsAnalysisDTO(statisticsItemId, bests.Count, bests.Count - points.Count, points, bands,
            BandWidth, described));
    }

    /// <summary>How old the latest hour of a facility may be to count as its current conditions.</summary>
    internal static readonly TimeSpan CurrentWindow = TimeSpan.FromDays(1);

    private static RiderConditionsReferenceDTO Describe(string kind, string? conditions, Guid? facility, CustomReference? custom,
        IReadOnlyDictionary<Guid, RiderConditionsReferenceFacilityDTO> averages, IReadOnlyDictionary<Guid, FacilityConditionsHour> latest, bool fallback)
    {
        if (custom is not null)
            return new RiderConditionsReferenceDTO(kind, null, null, custom.AirDensity, null, false, custom.Elevation, custom.Pressure,
                custom.Temperature, custom.RelativeHumidity);
        if (facility is not { } chosen)
            return new RiderConditionsReferenceDTO(kind, conditions, null, null,
                latest.Count == 1 && !fallback ? Utc(latest.Values.Single().HourStart) : null, fallback);
        var used = conditions == RiderConditionsReferenceQuery.Current ? OfHour(latest[chosen]) : averages[chosen];
        return new RiderConditionsReferenceDTO(kind, conditions, chosen, used.AirDensity, used.Time, false, Facilities: [used]);
    }

    private static RiderConditionsReferenceFacilityDTO OfHour(FacilityConditionsHour hour) =>
        new(hour.FacilityId, RiderConditionsReferenceQuery.Current, hour.AirDensity!.Value, hour.AirDensityEstimated,
            hour.Pressure, hour.Temperature, hour.RelativeHumidity, Utc(hour.HourStart));

    /// <summary>The mean of the results' own hours, for a facility with too few hours in the period.</summary>
    private static RiderConditionsReferenceFacilityDTO MeanOf(Guid facility, IReadOnlyList<FacilityConditionsHour> hours) =>
        new(facility, RiderConditionsReferenceQuery.Average, hours.Average(h => h.AirDensity!.Value),
            hours.Any(h => h.AirDensityEstimated), Mean(hours, h => h.Pressure), Mean(hours, h => h.Temperature),
            Mean(hours, h => h.RelativeHumidity), null);

    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));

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
