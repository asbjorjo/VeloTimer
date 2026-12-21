using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class FacilityConditionsAdminEndpoints
{
    /// <summary>
    /// <c>/api/admin/facilities/{facilityId}/conditions</c> (status) and <c>.../conditions/history?bucket&amp;from&amp;to</c>:
    /// and <c>POST .../conditions/observations</c> (start a station observation backfill):
    /// entry gate <c>Facilities.Admin</c>; Conditions checks <c>facility.manage</c> on the facility. Never cached.
    /// </summary>
    internal static void MapFacilityConditionsAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var conditions = endpoints.MapGroup("/admin/facilities/{facilityId:guid}/conditions")
            .RequireAuthorization(AccessPolicies.Facilities);
        conditions.MapGet("", async (Guid facilityId, [FromServices] IFacilityConditionsAdminService service, HttpContext http,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetStatusAsync(facilityId, cancellationToken));
        });
        conditions.MapGet("/history", async (Guid facilityId, [FromQuery] string? bucket, [FromQuery] DateTimeOffset? from,
            [FromQuery] DateTimeOffset? to, [FromServices] IFacilityConditionsAdminService service, HttpContext http,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetHistoryAsync(facilityId, bucket ?? "hour", from, to, cancellationToken));
        });
        conditions.MapPost("/observations", async (Guid facilityId, [FromBody] ObservationBackfillRequest request,
            [FromServices] IFacilityConditionsAdminService service, CancellationToken cancellationToken) =>
        {
            await service.StartObservationsAsync(facilityId, request.From, cancellationToken);
            return Results.NoContent();
        });
    }
}
