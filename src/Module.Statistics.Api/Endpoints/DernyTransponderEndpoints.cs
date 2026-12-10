using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Facility admins mark the transponders on their facility's dernies (docs/derny-paced-plan.md,
/// api/statistics-derny-contract.md). Facilities.Admin is the entry gate (facility.manage anywhere); each handler checks
/// the facility. A change queues the transponder's whole history for recompute in the same transaction: its recompute
/// derives its periods on track and queues the facility over every period that appeared or went away.
/// </summary>
internal static class DernyTransponderEndpoints
{
    internal static void MapDernyTransponderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var dernies = endpoints.MapGroup("/admin/facilities/{facilityId:guid}/derny-transponders")
            .RequireAuthorization(AccessPolicies.Facilities)
            .WithTags(["DernyTransponders"]);
        dernies.MapGet("", List)
            .WithName("ListDernyTransponders")
            .WithSummary("List the transponders marked as a derny at a facility")
            .Produces<DernyTranspondersDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        dernies.MapPut("{transponderId:guid}", Add)
            .WithName("AddDernyTransponder")
            .WithSummary("Mark a transponder as a derny at a facility and recompute its history there")
            .WithDescription("Idempotent. Times at the facility that overlap the transponder's periods on track become derny-paced once the recompute runs.")
            .Produces<DernyTranspondersDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        dernies.MapDelete("{transponderId:guid}", Remove)
            .WithName("RemoveDernyTransponder")
            .WithSummary("Stop treating a transponder as a derny at a facility and recompute its history there")
            .Produces<DernyTranspondersDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<bool> ManagesAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, Guid facilityId,
        CancellationToken cancellationToken) =>
        (await access.GetAsync(user, cancellationToken)).Has(AccessPermissions.FacilityManage, AccessScope.Facility(facilityId));

    private static async Task<Results<Ok<DernyTranspondersDTO>, ForbidHttpResult>> List(Guid facilityId, HttpContext http,
        ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        return TypedResults.Ok(await ReadAsync(storage, facilityId, cancellationToken));
    }

    private static async Task<Results<Ok<DernyTranspondersDTO>, ValidationProblem, ForbidHttpResult>> Add(Guid facilityId,
        Guid transponderId, HttpContext http, ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage,
        TimeProvider time, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        if (facilityId == Guid.Empty || transponderId == Guid.Empty)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["transponderId"] = ["Use a nonempty ID."] });
        var actor = Actor(user);

        return await StatisticsDefinitionTransaction.RunAsync<Results<Ok<DernyTranspondersDTO>, ValidationProblem, ForbidHttpResult>>(
            storage, async () =>
            {
                var existing = await storage.Set<DernyTransponder>()
                    .Where(d => d.FacilityId == facilityId).Select(d => d.TransponderId).ToListAsync(cancellationToken);
                if (!existing.Contains(transponderId))
                {
                    if (existing.Count >= DernyTransponderLimits.MaximumPerFacility)
                        return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                        {
                            ["transponderId"] = [$"A facility can have at most {DernyTransponderLimits.MaximumPerFacility} derny transponders."]
                        });
                    storage.Add(new DernyTransponder
                    {
                        FacilityId = facilityId, TransponderId = transponderId,
                        CreatedAtUtc = time.GetUtcNow().UtcDateTime, CreatedByUserId = actor
                    });
                    await StatisticsRecomputeScheduler.TransponderJobAsync(storage, transponderId, null, null, RecomputeReason.Configuration,
                        new RecomputeCause(RecomputeJobTrigger.DernyTransponder, transponderId, RequestedByUserId: actor), cancellationToken);
                    await storage.SaveChangesAsync(cancellationToken);
                    await storage.Database.CommitTransactionAsync(cancellationToken);
                    storage.ChangeTracker.Clear();
                }
                return TypedResults.Ok(await ReadAsync(storage, facilityId, cancellationToken));
            }, cancellationToken);
    }

    private static async Task<Results<Ok<DernyTranspondersDTO>, NotFound, ForbidHttpResult>> Remove(Guid facilityId,
        Guid transponderId, HttpContext http, ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        return await StatisticsDefinitionTransaction.RunAsync<Results<Ok<DernyTranspondersDTO>, NotFound, ForbidHttpResult>>(
            storage, async () =>
            {
                var removed = await storage.Set<DernyTransponder>()
                    .Where(d => d.FacilityId == facilityId && d.TransponderId == transponderId)
                    .ExecuteDeleteAsync(cancellationToken);
                if (removed == 0) return TypedResults.NotFound();
                await StatisticsRecomputeScheduler.TransponderJobAsync(storage, transponderId, null, null, RecomputeReason.Configuration,
                    new RecomputeCause(RecomputeJobTrigger.DernyTransponder, transponderId, RequestedByUserId: Actor(user)), cancellationToken);
                await storage.SaveChangesAsync(cancellationToken);
                await storage.Database.CommitTransactionAsync(cancellationToken);
                storage.ChangeTracker.Clear();
                return TypedResults.Ok(await ReadAsync(storage, facilityId, cancellationToken));
            }, cancellationToken);
    }

    private static Guid? Actor(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static async Task<DernyTranspondersDTO> ReadAsync(StatisticsDbContext storage, Guid facilityId,
        CancellationToken cancellationToken)
    {
        var rows = await storage.Set<DernyTransponder>().AsNoTracking()
            .Where(d => d.FacilityId == facilityId)
            .OrderBy(d => d.CreatedAtUtc).ThenBy(d => d.TransponderId)
            .ToListAsync(cancellationToken);
        return new(facilityId, rows.Select(d => new DernyTransponderDTO(d.TransponderId,
            new DateTimeOffset(DateTime.SpecifyKind(d.CreatedAtUtc, DateTimeKind.Utc)))).ToList());
    }
}
