using VeloTime.WebUI.Mud.Caching;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class StatisticsEndpoints
{
    internal static void MapStatisticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/statistics/public/discovery", GetPublicDiscovery).AllowAnonymous().CacheOutput(PublicOutputCache.Statistics);
        // The All results page is for signed-in users; not output cached, since that store holds anonymous responses only.
        endpoints.MapGet("/statistics/public/results", GetPublicResults).RequireAuthorization();
        endpoints.MapGet("/statistics/hall-of-fame", GetHallOfFame).AllowAnonymous().CacheOutput(PublicOutputCache.Statistics);
        endpoints.MapGet("/statistics/hall-of-fame/categories", GetHallOfFameCategories).AllowAnonymous().CacheOutput(PublicOutputCache.Statistics);
        endpoints.MapGet("/statistics/lap-totals", GetLapTotals).AllowAnonymous().CacheOutput(PublicOutputCache.LiveStatistics);

        endpoints.MapGet("/statistics/best-results", async (IStatisticsService statistics, CancellationToken cancellationToken,
            Guid? facilityId = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string? sport = null) =>
        {
            if (facilityId == Guid.Empty || (from.HasValue && to.HasValue && from >= to))
                return Results.Problem(detail: "Provide a nonempty facility ID and a time range with from before to.", statusCode: 400);
            if (sport is not null && !HallOfFameQuery.IsSportName(sport))
                return Results.Problem(detail: "Select a sport such as TrackCycling.", statusCode: 400);

            return Results.Ok(await statistics.GetBestResultsAsync(facilityId, from, to, cancellationToken, sport));
        }).AllowAnonymous().CacheOutput(PublicOutputCache.LiveStatistics);

        endpoints.MapGet("/statistics/activity", async (HttpContext http, IStatisticsService statistics, CancellationToken cancellationToken,
            DateTimeOffset? from = null, DateTimeOffset? to = null, Guid? facilityId = null, string? sport = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (from is not { } start || facilityId == Guid.Empty || (to.HasValue && start >= to))
                return Results.Problem(detail: "Provide a start, a nonempty facility ID and a time range with from before to.", statusCode: 400);
            if (sport is not null && !HallOfFameQuery.IsSportName(sport))
                return Results.Problem(detail: "Select a sport such as TrackCycling.", statusCode: 400);

            return Results.Ok(await statistics.GetActivityAsync(start, to, facilityId, cancellationToken, sport));
        }).AllowAnonymous().CacheOutput(PublicOutputCache.LiveStatistics);
    }

    private static async Task<IResult> GetHallOfFame(HttpContext http, IStatisticsService statistics,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
            .ToDictionary(pair => pair.Key, _ => new[] { "Supply each parameter exactly once." });
        if (duplicates.Count != 0) return Results.ValidationProblem(duplicates);
        var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
        if (!HallOfFameQuery.TryParse(values, out var request, out var errors))
            return Results.ValidationProblem(errors);
        return await PublicResponse(http, async () =>
            Results.Ok(await statistics.GetHallOfFameAsync(request, cancellationToken)));
    }

    private static async Task<IResult> GetHallOfFameCategories(HttpContext http, IStatisticsService statistics,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
        values["category"] = HallOfFameQuery.LapCategory;
        if (http.Request.Query.Any(pair => pair.Value.Count != 1 || pair.Key is "category" or "gender" or "ageGroup") ||
            !HallOfFameQuery.TryParse(values, out var request, out _))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["query"] = ["Supply at most a sport and a facility ID, each once."] });
        return await PublicResponse(http, async () =>
            Results.Ok(await statistics.GetHallOfFameCategoriesAsync(request.FacilityId, request.Sport, cancellationToken)));
    }

    /// <summary>Today's lap count and distance ranking: the Statistics lap-totals query, optionally at one facility.</summary>
    private static async Task<IResult> GetLapTotals(HttpContext http, IStatisticsService statistics,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
            .ToDictionary(pair => pair.Key, _ => new[] { "Supply each parameter exactly once." });
        if (duplicates.Count != 0) return Results.ValidationProblem(duplicates);
        var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
        PublicLapTotalsRequest? request;
        Dictionary<string, string[]> errors;
        var valid = values.Remove("facilityId", out var facilityId)
            ? PublicFacilityStatisticsQuery.TryParseLapTotals(facilityId, values, out request, out errors)
            : PublicFacilityStatisticsQuery.TryParseAllFacilityLapTotals(values, out request, out errors);
        if (!valid) return Results.ValidationProblem(errors);
        return await PublicResponse(http, async () =>
            Results.Ok(await statistics.GetLapTotalsAsync(request!, cancellationToken)));
    }

    private static async Task<IResult> GetPublicDiscovery(HttpContext http, IStatisticsService statistics,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.Request.Query.Count != 0)
            return Results.Problem(detail: "Discovery does not accept query parameters.", statusCode: 400);
        return await PublicResponse(http, async () =>
            Results.Ok(await statistics.GetPublicDiscoveryAsync(cancellationToken)));
    }

    private static async Task<IResult> GetPublicResults(HttpContext http, IStatisticsService statistics,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var duplicates = http.Request.Query.Where(pair => pair.Value.Count != 1)
            .ToDictionary(pair => pair.Key, _ => new[] { "Supply this query parameter exactly once." });
        if (duplicates.Count != 0) return Results.ValidationProblem(duplicates);
        var values = http.Request.Query.ToDictionary(pair => pair.Key, pair => (string?)pair.Value[0]);
        if (!PublicStatisticsQuery.TryParse(values, out var request, out var errors))
            return Results.ValidationProblem(errors);
        return await PublicResponse(http, async () =>
            Results.Ok(await statistics.GetPublicResultsAsync(request!, cancellationToken)));
    }

    private static async Task<IResult> PublicResponse(HttpContext http, Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (HttpRequestException exception)
        {
            // Public dependency messages are untrusted, even for validation/outage statuses.
            // Local query validation above keeps its safe, actionable details.
            var status = exception.StatusCode is { } upstream ? (int)upstream : 502;
            status = status is 400 or 401 or 403 or 404 or 409 or 503 ? status : 502;
            http.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("VeloTime.WebUI.PublicStatistics")
                .LogWarning("Public statistics request failed for {Path}, status {Status}", http.Request.Path.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty), status);
            return Results.Problem(statusCode: status, detail: status switch
            {
                400 => "Select an available configuration and valid public statistics filters.",
                409 => "The statistics definition must be corrected before these results can be loaded.",
                503 => "Public statistics is temporarily unavailable.",
                _ => "Public statistics could not be loaded."
            });
        }
    }
}