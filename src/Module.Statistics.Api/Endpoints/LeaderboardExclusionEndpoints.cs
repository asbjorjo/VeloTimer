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
/// Facility admins leave periods out of leaderboards and records, with a reason (docs/leaderboard-exclusions-plan.md,
/// api/statistics-leaderboard-exclusions-contract.md). Facilities.Admin is the entry gate (facility.manage anywhere); each
/// handler checks the facility. A change queues the facility over the old and new period in the same transaction, and
/// that recompute marks the entries.
/// </summary>
internal static class LeaderboardExclusionEndpoints
{
    internal static void MapLeaderboardExclusionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var exclusions = endpoints.MapGroup("/admin/facilities/{facilityId:guid}/leaderboard-exclusions")
            .RequireAuthorization(AccessPolicies.Facilities)
            .WithTags(["LeaderboardExclusions"]);
        exclusions.MapGet("", List)
            .WithName("ListLeaderboardExclusions")
            .WithSummary("List the periods at a facility that are left out of leaderboards, latest first");
        exclusions.MapPost("", Add)
            .WithName("AddLeaderboardExclusion")
            .WithSummary("Leave a period at a facility out of leaderboards and recompute it");
        exclusions.MapPut("{exclusionId:guid}", Replace)
            .WithName("ReplaceLeaderboardExclusion")
            .WithSummary("Change a period left out of leaderboards and recompute the old and the new period");
        exclusions.MapDelete("{exclusionId:guid}", Remove)
            .WithName("RemoveLeaderboardExclusion")
            .WithSummary("Let a period count on leaderboards again and recompute it");
    }

    private static async Task<bool> ManagesAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, Guid facilityId,
        CancellationToken cancellationToken) =>
        (await access.GetAsync(user, cancellationToken)).Has(AccessPermissions.FacilityManage, AccessScope.Facility(facilityId));

    private static async Task<Results<Ok<LeaderboardExclusionsDTO>, ForbidHttpResult>> List(Guid facilityId, HttpContext http,
        ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        var rows = await storage.Set<LeaderboardExclusion>().AsNoTracking().Where(p => p.FacilityId == facilityId)
            .OrderByDescending(p => p.StartsAtUtc).ThenBy(p => p.Id).ToListAsync(cancellationToken);
        return TypedResults.Ok(new LeaderboardExclusionsDTO(facilityId, rows.Select(Dto).ToList()));
    }

    private static async Task<Results<Ok<LeaderboardExclusionDTO>, ValidationProblem, ForbidHttpResult>> Add(Guid facilityId,
        SaveLeaderboardExclusionDTO request, HttpContext http, ClaimsPrincipal user, IAccessSnapshotResolver access,
        StatisticsDbContext storage, TimeProvider time, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        if (Errors(request) is { } invalid) return invalid;

        return await StatisticsDefinitionTransaction.RunAsync<Results<Ok<LeaderboardExclusionDTO>, ValidationProblem, ForbidHttpResult>>(
            storage, async () =>
            {
                if (await storage.Set<LeaderboardExclusion>().CountAsync(p => p.FacilityId == facilityId, cancellationToken)
                    >= LeaderboardExclusionRules.MaximumPerFacility)
                    return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["facilityId"] = [$"A facility can have at most {LeaderboardExclusionRules.MaximumPerFacility} excluded periods."]
                    });
                var now = time.GetUtcNow().UtcDateTime;
                var actor = Actor(user);
                var added = new LeaderboardExclusion
                {
                    Id = Guid.CreateVersion7(), FacilityId = facilityId, Kind = request.Kind, Reason = request.Reason.Trim(),
                    StartsAtUtc = request.StartsAtUtc.UtcDateTime, EndsAtUtc = request.EndsAtUtc.UtcDateTime,
                    CreatedAtUtc = now, CreatedByUserId = actor, UpdatedAtUtc = now, UpdatedByUserId = actor
                };
                storage.Add(added);
                Queue(storage, added, added.StartsAtUtc, added.EndsAtUtc, now, actor);
                await CommitAsync(storage, cancellationToken);
                return TypedResults.Ok(Dto(added));
            }, cancellationToken);
    }

    private static async Task<Results<Ok<LeaderboardExclusionDTO>, ValidationProblem, NotFound, ForbidHttpResult>> Replace(
        Guid facilityId, Guid exclusionId, SaveLeaderboardExclusionDTO request, HttpContext http, ClaimsPrincipal user,
        IAccessSnapshotResolver access, StatisticsDbContext storage, TimeProvider time, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        if (Errors(request) is { } invalid) return invalid;

        return await StatisticsDefinitionTransaction.RunAsync<Results<Ok<LeaderboardExclusionDTO>, ValidationProblem, NotFound, ForbidHttpResult>>(
            storage, async () =>
            {
                if (await FindAsync(storage, facilityId, exclusionId, cancellationToken) is not { } period) return TypedResults.NotFound();
                var before = (period.Kind, period.StartsAtUtc, period.EndsAtUtc);
                var now = time.GetUtcNow().UtcDateTime;
                period.Kind = request.Kind;
                period.Reason = request.Reason.Trim();
                period.StartsAtUtc = request.StartsAtUtc.UtcDateTime;
                period.EndsAtUtc = request.EndsAtUtc.UtcDateTime;
                period.UpdatedAtUtc = now;
                period.UpdatedByUserId = Actor(user);
                // A changed reason alone marks the same entries the same way. A moved period may leave a gap between the
                // two, so each is queued on its own.
                if (before != (period.Kind, period.StartsAtUtc, period.EndsAtUtc))
                {
                    if (before.StartsAtUtc <= period.EndsAtUtc && period.StartsAtUtc <= before.EndsAtUtc)
                        Queue(storage, period, before.StartsAtUtc < period.StartsAtUtc ? before.StartsAtUtc : period.StartsAtUtc,
                            before.EndsAtUtc > period.EndsAtUtc ? before.EndsAtUtc : period.EndsAtUtc, now, period.UpdatedByUserId);
                    else
                    {
                        Queue(storage, period, before.StartsAtUtc, before.EndsAtUtc, now, period.UpdatedByUserId);
                        Queue(storage, period, period.StartsAtUtc, period.EndsAtUtc, now, period.UpdatedByUserId);
                    }
                }
                await CommitAsync(storage, cancellationToken);
                return TypedResults.Ok(Dto(period));
            }, cancellationToken);
    }

    private static async Task<Results<NoContent, NotFound, ForbidHttpResult>> Remove(Guid facilityId, Guid exclusionId,
        HttpContext http, ClaimsPrincipal user, IAccessSnapshotResolver access, StatisticsDbContext storage, TimeProvider time,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!await ManagesAsync(user, access, facilityId, cancellationToken)) return TypedResults.Forbid();
        return await StatisticsDefinitionTransaction.RunAsync<Results<NoContent, NotFound, ForbidHttpResult>>(
            storage, async () =>
            {
                if (await FindAsync(storage, facilityId, exclusionId, cancellationToken) is not { } period) return TypedResults.NotFound();
                storage.Remove(period);
                Queue(storage, period, period.StartsAtUtc, period.EndsAtUtc, time.GetUtcNow().UtcDateTime, Actor(user));
                await CommitAsync(storage, cancellationToken);
                return TypedResults.NoContent();
            }, cancellationToken);
    }

    private static Task<LeaderboardExclusion?> FindAsync(StatisticsDbContext storage, Guid facilityId, Guid exclusionId,
        CancellationToken cancellationToken) =>
        storage.Set<LeaderboardExclusion>().SingleOrDefaultAsync(p => p.FacilityId == facilityId && p.Id == exclusionId, cancellationToken);

    /// <summary>Queues the facility over the period. One that has not started yet has nothing to re-mark: live recomputes read it.</summary>
    private static void Queue(StatisticsDbContext storage, LeaderboardExclusion period, DateTime from, DateTime to, DateTime now, Guid? actor)
    {
        if (from > now) return;
        StatisticsRecomputeScheduler.Facility(storage, period.FacilityId, RecomputeReason.Configuration,
            new RecomputeCause(RecomputeJobTrigger.LeaderboardExclusion, period.Id, period.Reason, actor),
            from - LeaderboardExclusions.RecomputeMargin, to + LeaderboardExclusions.RecomputeMargin);
    }

    private static async Task CommitAsync(StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        await storage.SaveChangesAsync(cancellationToken);
        await storage.Database.CommitTransactionAsync(cancellationToken);
        storage.ChangeTracker.Clear();
    }

    private static ValidationProblem? Errors(SaveLeaderboardExclusionDTO request) =>
        LeaderboardExclusionRules.Validate(request.Kind, request.Reason, request.StartsAtUtc, request.EndsAtUtc) is { Count: > 0 } errors
            ? TypedResults.ValidationProblem(errors) : null;

    private static Guid? Actor(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static LeaderboardExclusionDTO Dto(LeaderboardExclusion period) => new(period.Id, period.FacilityId, period.Kind,
        period.Reason, Utc(period.StartsAtUtc), Utc(period.EndsAtUtc), Utc(period.CreatedAtUtc), Utc(period.UpdatedAtUtc));

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
