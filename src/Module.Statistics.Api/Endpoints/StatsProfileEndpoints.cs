using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.DeviceData;

namespace VeloTime.Module.Statistics.Api.Endpoints;

internal static class StatsProfileEndpoints
{
    internal static void MapStatsProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var profiles = endpoints.MapGroup("/profiles")
            .RequireAuthorization("Statistics.Read")
            .WithTags(["StatsProfiles"]);

        profiles.MapGet("", GetAllStatsProfiles)
            .WithName("GetAllStatsProfiles")
            .WithSummary("List statistics profiles: public ones and the caller's own, or every profile for platform statistics administrators and service accounts")
            .Produces<List<StatsProfileResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        profiles.MapPost("/public-names", ResolvePublicProfileNames)
            .WithName("ResolvePublicProfileNames")
            .WithSummary($"Resolve the profile names of up to {ResolvePublicProfileNamesRequest.MaxUserIds} users whose statistics profile is public; other users are left out")
            .Produces<IReadOnlyList<PublicProfileNameDTO>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);

        profiles.MapGet("{userId}", GetStatsProfileById)
            .WithName("GetStatsProfileById")
            .WithSummary("Get a statistics profile; a private profile is 404 unless the caller is its owner, their coach, a platform statistics administrator or a service account")
            .Produces<StatsProfileResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        profiles.MapPost("", CreateStatsProfile)
            .WithName("CreateStatsProfile")
            .Produces<StatsProfileResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status401Unauthorized)
            .RequireAuthorization(AccessPolicies.Statistics);

        profiles.MapPost("/ensure", EnsureStatsProfile)
            .WithName("EnsureStatsProfile")
            .WithSummary("Create a missing statistics profile without overwriting existing preferences")
            .WithDescription("Returns 201 with a Location header when created, or 200 with the existing profile unchanged. Requested name and visibility are used only on creation.")
            .Produces<StatsProfileResponse>(StatusCodes.Status200OK)
            .Produces<StatsProfileResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .RequireAuthorization(AccessPolicies.Statistics);

        profiles.MapPut("{userId}", UpdateStatsProfile)
            .WithName("UpdateStatsProfile")
            .RequireAuthorization(AccessPolicies.Statistics)
            .Produces<StatsProfileResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        profiles.MapDelete("{userId}", DeleteStatsProfile)
            .WithName("DeleteStatsProfile")
            .RequireAuthorization(AccessPolicies.Statistics)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// Whether the caller sees every profile, private ones included: a service account or a holder of
    /// <c>statistics.definitions.manage</c> on the platform (the existing admin tools, decision 2).
    /// </summary>
    private static async Task<bool> SeesAllProfilesAsync(ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken) =>
        AdministrationAuthorization.IsServiceAccount(user) ||
        (await access.GetAsync(user, cancellationToken)).Has(AccessPermissions.StatisticsDefinitionsManage, AccessScope.Platform);

    /// <summary>
    /// Get the statistics profiles the caller may see: public profiles and the caller's own, or all of them for
    /// platform statistics administrators and service accounts.
    /// </summary>
    private static async Task<Ok<List<StatsProfileResponse>>> GetAllStatsProfiles(
        ClaimsPrincipal user,
        IAccessSnapshotResolver access,
        StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        var query = storage.Set<StatsProfile>().AsNoTracking();
        if (!await SeesAllProfilesAsync(user, access, cancellationToken))
        {
            var caller = AdministrationAuthorization.UserId(user);
            query = caller is { } self
                ? query.Where(p => p.IsPublic || p.UserId == self)
                : query.Where(p => p.IsPublic);
        }

        var profiles = await query
            .Select(p => new StatsProfileResponse(
                p.UserId,
                p.ProfileName,
                p.IsPublic))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(profiles);
    }

    /// <summary>
    /// Get a specific statistics profile by user ID. A private profile is reported as missing unless the caller is
    /// its owner, holds <c>rider.view</c> on exactly that rider (a coach), or sees every profile.
    /// </summary>
    private static async Task<Results<Ok<StatsProfileResponse>, NotFound>> GetStatsProfileById(
        Guid userId,
        ClaimsPrincipal user,
        IAccessSnapshotResolver access,
        StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        var profile = await storage.Set<StatsProfile>()
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken);

        if (profile == null)
        {
            return TypedResults.NotFound();
        }

        if (!profile.IsPublic && AdministrationAuthorization.UserId(user) != userId && !await MayReadPrivateAsync(userId, user, access, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(new StatsProfileResponse(
            profile.UserId,
            profile.ProfileName,
            profile.IsPublic));
    }

    private static async Task<bool> MayReadPrivateAsync(Guid userId, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.IsServiceAccount(user)) return true;
        var snapshot = await access.GetAsync(user, cancellationToken);
        return snapshot.Has(AccessPermissions.StatisticsDefinitionsManage, AccessScope.Platform) ||
               snapshot.HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(userId));
    }

    /// <summary>
    /// Resolve a bounded batch of public profile names for any signed-in user. Users without a profile or with a private
    /// one are left out, whoever asks.
    /// </summary>
    private static async Task<Results<Ok<IReadOnlyList<PublicProfileNameDTO>>, ProblemHttpResult>> ResolvePublicProfileNames(
        ResolvePublicProfileNamesRequest request,
        StatisticsDbContext storage,
        CancellationToken cancellationToken)
    {
        if (request?.UserIds is null || request.UserIds.Count > ResolvePublicProfileNamesRequest.MaxUserIds ||
            request.UserIds.Any(id => id == Guid.Empty))
            return TypedResults.Problem(detail: $"Provide at most {ResolvePublicProfileNamesRequest.MaxUserIds} valid user IDs.", statusCode: 400);
        var ids = request.UserIds.Distinct().ToArray();
        if (ids.Length == 0) return TypedResults.Ok<IReadOnlyList<PublicProfileNameDTO>>([]);
        var names = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.IsPublic && ids.Contains(profile.UserId))
            .Select(profile => new PublicProfileNameDTO(profile.UserId, profile.ProfileName))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<PublicProfileNameDTO>>(names);
    }

    /// <summary>
    /// Create a new statistics profile
    /// </summary>
    private static async Task<Results<Created<StatsProfileResponse>, BadRequest<string>, Conflict<string>>> CreateStatsProfile(
        CreateStatsProfileRequest request,
        StatsProfileCreationService service,
        CancellationToken cancellationToken)
    {
        if (request.UserId == Guid.Empty)
            return TypedResults.BadRequest("A valid user ID is required.");
        if (string.IsNullOrWhiteSpace(request.ProfileName))
        {
            return TypedResults.BadRequest("Profile name cannot be empty.");
        }

        var (profile, created) = await service.EnsureAsync(request.UserId, request.ProfileName, request.IsPublic, cancellationToken);
        if (!created)
        {
            return TypedResults.Conflict("A profile for this user already exists.");
        }

        return TypedResults.Created(
            $"/api/statistics/profiles/{profile.UserId}",
            new StatsProfileResponse(profile.UserId, profile.ProfileName, profile.IsPublic));
    }

    private static async Task<Results<Created<StatsProfileResponse>, Ok<StatsProfileResponse>, BadRequest<string>>> EnsureStatsProfile(
        CreateStatsProfileRequest request, StatsProfileCreationService service, CancellationToken cancellationToken)
    {
        if (request.UserId == Guid.Empty)
            return TypedResults.BadRequest("A valid user ID is required.");
        if (string.IsNullOrWhiteSpace(request.ProfileName))
            return TypedResults.BadRequest("Profile name cannot be empty.");

        var (profile, created) = await service.EnsureAsync(request.UserId, request.ProfileName, request.IsPublic, cancellationToken);
        var response = new StatsProfileResponse(profile.UserId, profile.ProfileName, profile.IsPublic);
        return created
            ? TypedResults.Created($"/api/statistics/profiles/{profile.UserId}", response)
            : TypedResults.Ok(response);
    }

    /// <summary>
    /// Update an existing statistics profile
    /// </summary>
    private static async Task<Results<Ok<StatsProfileResponse>, NotFound, BadRequest<string>>> UpdateStatsProfile(
        Guid userId,
        UpdateStatsProfileRequest request,
        StatisticsDbContext storage,
        HybridCache cache,
        ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory)
    {
        if (string.IsNullOrWhiteSpace(request.ProfileName))
        {
            return TypedResults.BadRequest("Profile name cannot be empty.");
        }

        var profile = await storage.Set<StatsProfile>()
            .FirstOrDefaultAsync(p => p.UserId == userId);

        if (profile == null)
        {
            return TypedResults.NotFound();
        }

        // Update the properties on the existing profile
        profile.ProfileName = request.ProfileName;
        profile.IsPublic = request.IsPublic;

        await storage.SaveChangesAsync();
        await EvictPublicLeaderboardsAsync(cache, invalidation, loggerFactory);

        return TypedResults.Ok(new StatsProfileResponse(
            profile.UserId,
            profile.ProfileName,
            profile.IsPublic));
    }

    /// <summary>
    /// Delete a statistics profile
    /// </summary>
    private static async Task<Results<NoContent, NotFound>> DeleteStatsProfile(
        Guid userId,
        StatisticsDbContext storage,
        HybridCache cache,
        ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory)
    {
        var profile = await storage.Set<StatsProfile>()
            .FirstOrDefaultAsync(p => p.UserId == userId);

        if (profile == null)
        {
            return TypedResults.NotFound();
        }

        // The rider's device recordings (heart rate, power), weight and race marks go with the profile, in the same transaction: they have no
        // foreign key to it, and without the profile there is no page left to delete them from.
        await using (var transaction = await storage.Database.BeginTransactionAsync())
        {
            // The recordings first, as deleting one does: a rider's delete running now is waited for, not deadlocked with.
            await storage.Set<DeviceRecording>().Where(r => r.UserId == userId)
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.TimeEnd, x => x.TimeEnd));
            await storage.Set<DeviceRecordingData>().Where(d => storage.Set<DeviceRecording>().Any(r => r.Id == d.RecordingId && r.UserId == userId))
                .ExecuteDeleteAsync();
            await storage.Set<DeviceRecording>().Where(r => r.UserId == userId).ExecuteDeleteAsync();
            // After the recordings, as an upload and a delete do. A power bests refresh running now has stored its rows once the
            // lock is free, and a later one finds no recordings.
            await SessionPowerBests.LockAsync(storage, userId, CancellationToken.None);
            await storage.Set<SessionPower>().Where(p => p.UserId == userId).ExecuteDeleteAsync();
            await storage.Set<RiderTotalMass>().Where(m => m.UserId == userId).ExecuteDeleteAsync();
            await storage.Set<RaceEffortMark>().Where(m => m.UserId == userId).ExecuteDeleteAsync();
            // What the rider wrote about team rides goes too, and their id from what others wrote. In one statement, so that somebody saving a
            // note at the same moment cannot fail the deletion. Without riders a note belongs to no ride, and nobody can reach it.
            await storage.Set<TeamEffortNote>().Where(n => n.WrittenByUserId == userId).ExecuteDeleteAsync();
            if (storage.Database.IsNpgsql())
                await storage.Database.ExecuteSqlAsync($"UPDATE statistics.team_effort_note SET riders = array_remove(riders, {userId}) WHERE {userId} = ANY(riders)");
            else
            {
                foreach (var note in await storage.Set<TeamEffortNote>().Where(n => n.Riders.Contains(userId)).ToListAsync()) note.Riders = [.. note.Riders.Where(r => r != userId)];
                await storage.SaveChangesAsync();
            }
            await storage.Set<TeamEffortNote>().Where(n => n.Riders.Count == 0).ExecuteDeleteAsync();
            storage.Set<StatsProfile>().Remove(profile);
            await storage.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        await EvictPublicLeaderboardsAsync(cache, invalidation, loggerFactory);

        return TypedResults.NoContent();
    }

    /// <summary>
    /// Cached leaderboards carry profile names and visibility, so evict them after a committed change.
    /// The change itself is durable; an eviction failure is logged and the leaderboards catch up when
    /// their entries expire.
    /// </summary>
    internal static async Task EvictPublicLeaderboardsAsync(HybridCache cache, ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("VeloTime.Module.Statistics.Api.StatsProfiles");
        try
        {
            await StatisticsCacheInvalidation.InvalidateAsync(cache, logger, [], [StatisticsCacheTags.PublicLeaderboards], invalidation);
        }
        catch (AggregateException)
        {
            // InvalidateAsync already logged the failed eviction.
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError(exception, "Public leaderboard cache eviction could not run after a profile change.");
        }
    }
}

/// <summary>
/// Response DTO for StatsProfile
/// </summary>
public record StatsProfileResponse(
    Guid UserId,
    string ProfileName,
    bool IsPublic);

/// <summary>
/// Request DTO for creating a new StatsProfile
/// </summary>
public record CreateStatsProfileRequest(
    Guid UserId,
    string ProfileName,
    bool IsPublic = true);

/// <summary>
/// Request DTO for updating an existing StatsProfile
/// </summary>
public record UpdateStatsProfileRequest(
    string ProfileName,
    bool IsPublic);
