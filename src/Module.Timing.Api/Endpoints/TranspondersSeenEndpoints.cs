using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api.Endpoints;

/// <summary>
/// "Transponders seen here" for one facility (api/timing-loop-health-contract.md). The route opens for
/// transponders.view on any facility; the handler checks it on the requested facility.
/// </summary>
internal static class TranspondersSeenEndpoints
{
    internal static void MapTranspondersSeenEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/facilities/{facilityId:guid}/transponders-seen", ListTranspondersSeen)
            .RequireAuthorization(AdministrationAuthorization.TranspondersSeenPolicy)
            .WithTags(["LoopHealth"])
            .WithName("ListTranspondersSeenAtFacility")
            .WithSummary("Transponders read at the facility's timing points in the last days (1 to 30, default 7), newest first, at most 500")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<Ok<IReadOnlyList<TransponderSeenDTO>>, ProblemHttpResult, ForbidHttpResult>> ListTranspondersSeen(
        Guid facilityId, ClaimsPrincipal user, IAccessSnapshotResolver access, [FromServices] TranspondersSeenService service,
        TimeProvider clock, HttpContext http, CancellationToken cancellationToken, int days = TranspondersSeenService.DefaultDays)
    {
        if (!(await access.GetAsync(user, cancellationToken)).Has(AccessPermissions.TranspondersView, AccessScope.Facility(facilityId)))
            return TypedResults.Forbid();
        if (days is < 1 or > TranspondersSeenService.MaxDays)
            return TypedResults.Problem(detail: $"days must be between 1 and {TranspondersSeenService.MaxDays}.", statusCode: StatusCodes.Status400BadRequest);
        http.Response.Headers.CacheControl = "no-store";
        var to = clock.GetUtcNow().UtcDateTime;
        return TypedResults.Ok(await service.ListAsync(facilityId, to.AddDays(-days), to, cancellationToken));
    }
}
