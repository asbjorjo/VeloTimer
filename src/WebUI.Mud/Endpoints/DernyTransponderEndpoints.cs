using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class DernyTransponderEndpoints
{
    /// <summary>
    /// <c>/api/admin/facilities/{facilityId}/derny-transponders</c> (GET, and PUT/DELETE <c>/{transponderId}</c>): entry gate
    /// <c>Facilities.Admin</c>; Statistics checks <c>facility.manage</c> on the facility. Each answers the facility's derny
    /// transponder ids.
    /// </summary>
    internal static void MapDernyTransponderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var dernies = endpoints.MapGroup("/admin/facilities/{facilityId:guid}/derny-transponders")
            .RequireAuthorization(AccessPolicies.Facilities);
        dernies.MapGet("", async (Guid facilityId, [FromServices] IDernyTransponderService service, HttpContext http,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ListAsync(facilityId, cancellationToken));
        });
        dernies.MapPut("/{transponderId:guid}", async (Guid facilityId, Guid transponderId,
            [FromServices] IDernyTransponderService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.AddAsync(facilityId, transponderId, cancellationToken)));
        dernies.MapDelete("/{transponderId:guid}", async (Guid facilityId, Guid transponderId,
            [FromServices] IDernyTransponderService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.RemoveAsync(facilityId, transponderId, cancellationToken)));
    }
}
