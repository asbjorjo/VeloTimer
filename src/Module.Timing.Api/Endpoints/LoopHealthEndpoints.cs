using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api.Endpoints;

/// <summary>
/// Loop health reads (docs/loop-health-plan.md §4). Open to timing.view or timing.manage on any facility; each
/// installation is checked against its current facility and the overview lists only permitted installations. Times are UTC.
/// </summary>
internal static class LoopHealthEndpoints
{
    private static readonly TimeSpan DefaultRange = TimeSpan.FromHours(24);

    internal static void MapLoopHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/admin").RequireAuthorization(AccessPolicies.TimingView)
            .WithTags(["LoopHealth"]);
        admin.MapGet("/loop-health", GetOverview).WithName("GetLoopHealthOverview")
            .WithSummary("Current state of every loop and agent: latest status sample, the last hour's passings and the derived agent health; facilityId narrows to one facility");
        admin.MapGet("/installations/{id:guid}/loop-health", GetSeries).WithName("GetLoopHealthSeries")
            .WithSummary("Loop status and passing signal series for an installation; range defaults to the last 24 hours")
            .RequireInstallationView();
        admin.MapGet("/installations/{id:guid}/loop-health/transponders", GetTransponders).WithName("GetLoopHealthTransponders")
            .WithSummary("Transponders the decoders flagged with low strength or low hits in the range, weakest first")
            .RequireInstallationView();
    }

    private static async Task<Ok<LoopHealthOverview>> GetOverview([FromServices] LoopHealthService service, TimeProvider clock,
        HttpContext http, IAccessSnapshotResolver access, CancellationToken cancellationToken, Guid? facilityId = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        var facilities = TimingAccess.FacilitiesWithAny(await access.GetAsync(http.User, cancellationToken), TimingAccess.ViewPermissions)?.ToList();
        // A facility the caller may not view narrows to nothing, the same as a facility without installations.
        if (facilityId is { } only && only != Guid.Empty)
            facilities = facilities is null || facilities.Contains(only) ? [only] : [];
        return TypedResults.Ok(await service.GetOverviewAsync(clock.GetUtcNow().UtcDateTime, cancellationToken, facilities));
    }

    private static async Task<Results<Ok<LoopHealthSeries>, NotFound, ProblemHttpResult>> GetSeries(Guid id,
        [FromServices] LoopHealthService service, TimeProvider clock, HttpContext http, CancellationToken cancellationToken,
        DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? bucket = null, [FromQuery] Guid[]? timingPointId = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (from, to) = Range(fromUtc, toUtc, clock);
        try
        {
            var series = await service.GetSeriesAsync(id, from, to, bucket, timingPointId, cancellationToken);
            return series is null ? TypedResults.NotFound() : TypedResults.Ok(series);
        }
        catch (ArgumentException exception)
        {
            return TypedResults.Problem(detail: exception.Message, statusCode: 400);
        }
    }

    private static async Task<Results<Ok<IReadOnlyList<LoopHealthTransponder>>, NotFound, ProblemHttpResult>> GetTransponders(Guid id,
        [FromServices] LoopHealthService service, TimeProvider clock, HttpContext http, CancellationToken cancellationToken,
        DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (from, to) = Range(fromUtc, toUtc, clock);
        try
        {
            var transponders = await service.GetWeakTranspondersAsync(id, from, to, cancellationToken);
            return transponders is null ? TypedResults.NotFound() : TypedResults.Ok(transponders);
        }
        catch (ArgumentException exception)
        {
            return TypedResults.Problem(detail: exception.Message, statusCode: 400);
        }
    }

    private static (DateTime From, DateTime To) Range(DateTimeOffset? fromUtc, DateTimeOffset? toUtc, TimeProvider clock)
    {
        var to = toUtc?.UtcDateTime ?? clock.GetUtcNow().UtcDateTime;
        var from = fromUtc?.UtcDateTime ?? to - DefaultRange;
        return (from, to);
    }
}
