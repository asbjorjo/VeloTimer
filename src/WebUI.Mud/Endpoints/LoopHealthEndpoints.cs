using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Common;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class LoopHealthEndpoints
{
    internal static void MapLoopHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var health = endpoints.MapGroup("/admin/timing").RequireAuthorization(AdministrationAuthorization.TimingViewPolicy);
        health.MapGet("/loop-health", async ([FromServices] ILoopHealthAdministrationService service, HttpContext http, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetOverviewAsync(cancellationToken));
        });
        health.MapGet("/installations/{id:guid}/loop-health", async (Guid id, DateTimeOffset fromUtc, DateTimeOffset toUtc,
            [FromServices] ILoopHealthAdministrationService service, HttpContext http, CancellationToken cancellationToken, string bucket = "auto",
            [FromQuery] Guid[]? timingPointId = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetSeriesAsync(id, fromUtc, toUtc, bucket, timingPointId ?? [], cancellationToken));
        });
        health.MapGet("/installations/{id:guid}/loop-health/transponders", async (Guid id, DateTimeOffset fromUtc, DateTimeOffset toUtc,
            [FromServices] ILoopHealthAdministrationService service, HttpContext http, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetTranspondersAsync(id, fromUtc, toUtc, cancellationToken));
        });
    }
}
