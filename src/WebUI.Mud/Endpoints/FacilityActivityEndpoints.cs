using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class FacilityActivityEndpoints
{
    /// <summary>
    /// <c>/api/admin/facilities/{facilityId}/activity</c> and <c>.../activity/heatmap</c>: entry gate
    /// <c>Facility.Overview</c>; Statistics checks <c>facility.manage</c>, <c>timing.view</c> or <c>timing.manage</c> on the
    /// facility (api/statistics-facility-activity-contract.md).
    /// </summary>
    internal static void MapFacilityActivityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var activity = endpoints.MapGroup("/admin/facilities/{facilityId:guid}/activity")
            .RequireAuthorization(AccessPolicies.FacilityOverview);
        activity.MapGet("", async (Guid facilityId, [FromServices] IFacilityActivityService service, HttpContext http,
            CancellationToken cancellationToken, string bucket = "day", int count = 30, string timeZone = "Europe/Oslo",
            DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetSeriesAsync(facilityId, new FacilityActivityPeriod(bucket, count, from, to), timeZone, cancellationToken));
        });
        activity.MapGet("/heatmap", async (Guid facilityId, [FromServices] IFacilityActivityService service, HttpContext http,
            CancellationToken cancellationToken, string bucket = "day", int count = 30, string timeZone = "Europe/Oslo",
            DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetHeatmapAsync(facilityId, new FacilityActivityPeriod(bucket, count, from, to), timeZone, cancellationToken));
        });
        endpoints.MapGet("/admin/facilities/{facilityId:guid}/attention", async (Guid facilityId,
                [FromServices] IFacilityActivityService service, HttpContext http, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Results.Ok(await service.GetAttentionAsync(facilityId, cancellationToken));
            })
            .RequireAuthorization(AccessPolicies.FacilityOverview);
        endpoints.MapGet("/admin/facilities/{facilityId:guid}/overview", async (Guid facilityId,
                [FromServices] IFacilityOverviewService service, HttpContext http, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Results.Ok(await service.GetAsync(facilityId, cancellationToken));
            })
            .RequireAuthorization(AccessPolicies.FacilityOverview);
    }
}
