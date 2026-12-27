using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class LeaderboardExclusionBffEndpoints
{
    /// <summary>
    /// <c>/api/admin/facilities/{facilityId}/leaderboard-exclusions</c> (GET, POST, and PUT/DELETE <c>/{exclusionId}</c>): entry
    /// gate <c>Facilities.Admin</c>; Statistics validates and checks <c>facility.manage</c> on the facility.
    /// </summary>
    internal static void MapLeaderboardExclusionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var exclusions = endpoints.MapGroup("/admin/facilities/{facilityId:guid}/leaderboard-exclusions")
            .RequireAuthorization(AccessPolicies.Facilities);
        exclusions.MapGet("", async (Guid facilityId, [FromServices] ILeaderboardExclusionService service, HttpContext http,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ListAsync(facilityId, cancellationToken));
        });
        exclusions.MapPost("", async (Guid facilityId, SaveLeaderboardExclusionDTO exclusion,
            [FromServices] ILeaderboardExclusionService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.AddAsync(facilityId, exclusion, cancellationToken)));
        exclusions.MapPut("/{exclusionId:guid}", async (Guid facilityId, Guid exclusionId, SaveLeaderboardExclusionDTO exclusion,
            [FromServices] ILeaderboardExclusionService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.ReplaceAsync(facilityId, exclusionId, exclusion, cancellationToken)));
        exclusions.MapDelete("/{exclusionId:guid}", async (Guid facilityId, Guid exclusionId,
            [FromServices] ILeaderboardExclusionService service, CancellationToken cancellationToken) =>
        {
            await service.RemoveAsync(facilityId, exclusionId, cancellationToken);
            return Results.NoContent();
        });
    }
}
