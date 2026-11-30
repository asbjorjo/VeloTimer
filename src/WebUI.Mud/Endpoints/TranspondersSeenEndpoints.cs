using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Common;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class TranspondersSeenEndpoints
{
    /// <summary>
    /// <c>GET /api/admin/timing/facilities/{facilityId}/transponders-seen?days=7</c>: entry gate <c>Transponders.Seen</c>;
    /// Timing then checks <c>transponders.view</c> on the facility (403 otherwise). Owners are names or "private", never ids.
    /// </summary>
    internal static void MapTranspondersSeenEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/admin/timing/facilities/{facilityId:guid}/transponders-seen", async (Guid facilityId,
            [FromServices] ITranspondersSeenService service, HttpContext http, CancellationToken cancellationToken,
            int days = TranspondersSeenDays.Default) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ListAsync(facilityId, days, cancellationToken));
        }).RequireAuthorization(AdministrationAuthorization.TranspondersSeenPolicy);
}
