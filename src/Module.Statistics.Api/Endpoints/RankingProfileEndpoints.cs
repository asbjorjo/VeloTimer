using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// The signed-in rider's ranking details (docs/ranking-groups-plan.md): date of birth and gender category for gendered
/// and age-grouped rankings. Only the rider reads or writes them; no other route returns them. Also the rider's own
/// public/private switch and display name for public statistics.
/// </summary>
internal static class RankingProfileEndpoints
{
    internal static void MapRankingProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapGet("/ranking-profile", Get).WithName("GetOwnRankingProfile")
            .WithSummary("Get the signed-in rider's date of birth and gender category for rankings (both null when unset) and the birthday flag switch")
            .Produces<RankingProfileDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapPut("/ranking-profile", Save).WithName("SaveOwnRankingProfile")
            .WithSummary("Replace the signed-in rider's date of birth, gender category and birthday flag switch; null clears a value")
            .Produces<RankingProfileDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapGet("/profile-visibility", GetVisibility).WithName("GetOwnProfileVisibility")
            .WithSummary("Get whether the signed-in rider shows in public statistics; true when the rider has no profile yet")
            .Produces<ProfileVisibilityDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapPut("/profile-visibility", SaveVisibility).WithName("SaveOwnProfileVisibility")
            .WithSummary("Set whether the signed-in rider shows in public statistics")
            .Produces<ProfileVisibilityDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapGet("/profile-name", GetName).WithName("GetOwnProfileName")
            .WithSummary("Get the signed-in rider's statistics display name; isDefault is true while it is the placeholder a new rider gets")
            .Produces<ProfileNameDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapPut("/profile-name", SaveName).WithName("SaveOwnProfileName")
            .WithSummary("Set the signed-in rider's statistics display name, trimmed with whitespace runs collapsed")
            .Produces<ProfileNameDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<Ok<ProfileNameDTO>, ForbidHttpResult>> GetName(ClaimsPrincipal user,
        HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var name = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.UserId == rider)
            .Select(profile => profile.ProfileName)
            .SingleOrDefaultAsync(cancellationToken) ?? ProfileNames.Placeholder(rider);
        return TypedResults.Ok(new ProfileNameDTO(name, ProfileNames.IsPlaceholder(rider, name)));
    }

    private static async Task<Results<Ok<ProfileNameDTO>, ValidationProblem, ForbidHttpResult>> SaveName(
        ProfileNameDTO request, ClaimsPrincipal user, StatisticsDbContext storage,
        StatsProfileCreationService profiles, HybridCache cache, ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        if (!ProfileNames.IsValid(request?.Name))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["name"] = [$"Enter a name of {ProfileNames.MinLength} to {ProfileNames.MaxLength} characters."]
            });
        var name = ProfileNames.Normalize(request!.Name);
        // A rider without results yet has no profile; create it public with the chosen name, like the processor would.
        var (_, created) = await profiles.EnsureAsync(rider, name, isPublic: true, cancellationToken);
        if (!created)
            await storage.Set<StatsProfile>().Where(profile => profile.UserId == rider)
                .ExecuteUpdateAsync(set => set.SetProperty(profile => profile.ProfileName, name), cancellationToken);
        await StatsProfileEndpoints.EvictPublicLeaderboardsAsync(cache, invalidation, loggerFactory);
        return TypedResults.Ok(new ProfileNameDTO(name));
    }

    private static async Task<Results<Ok<ProfileVisibilityDTO>, ForbidHttpResult>> GetVisibility(ClaimsPrincipal user,
        HttpContext http, StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var isPublic = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.UserId == rider)
            .Select(profile => (bool?)profile.IsPublic)
            .SingleOrDefaultAsync(cancellationToken);
        // A rider without results yet has no profile; the processor creates it public.
        return TypedResults.Ok(new ProfileVisibilityDTO(isPublic ?? true));
    }

    private static async Task<Results<Ok<ProfileVisibilityDTO>, ForbidHttpResult>> SaveVisibility(
        ProfileVisibilityDTO request, ClaimsPrincipal user, StatisticsDbContext storage,
        StatsProfileCreationService profiles, HybridCache cache, ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        // Create the profile with the requested visibility when the rider has none yet, so a rider can go private
        // before their first lap.
        await profiles.EnsureAsync(rider, ProfileNames.Placeholder(rider), request.IsPublic, cancellationToken);
        await storage.Set<StatsProfile>().Where(profile => profile.UserId == rider)
            .ExecuteUpdateAsync(set => set.SetProperty(profile => profile.IsPublic, request.IsPublic), cancellationToken);
        await StatsProfileEndpoints.EvictPublicLeaderboardsAsync(cache, invalidation, loggerFactory);
        return TypedResults.Ok(new ProfileVisibilityDTO(request.IsPublic));
    }

    private static async Task<Results<Ok<RankingProfileDTO>, ForbidHttpResult>> Get(ClaimsPrincipal user, HttpContext http,
        StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var profile = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.UserId == rider)
            .Select(profile => new RankingProfileDTO(profile.BirthDate, profile.Gender, profile.ShowBirthday))
            .SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(profile ?? new RankingProfileDTO(null, null));
    }

    private static async Task<Results<Ok<RankingProfileDTO>, ValidationProblem, ForbidHttpResult>> Save(
        RankingProfileDTO request, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage,
        StatsProfileCreationService profiles, HybridCache cache, ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        var today = DateOnly.FromDateTime((http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        var errors = new Dictionary<string, string[]>();
        // UTC today, with a day's grace so a rider east of UTC can enter a birth date that is already today for them.
        if (!RankingGroups.IsBirthDate(request.BirthDate, today.AddDays(1)))
            errors["birthDate"] = [$"Enter a date of birth from {RankingGroups.MinBirthDate:yyyy-MM-dd} to today, or leave it empty."];
        if (request.Gender is not null && !RankingGroups.IsGender(request.Gender))
            errors["gender"] = ["Select Female or Male, or leave it empty."];
        if (errors.Count != 0) return TypedResults.ValidationProblem(errors);

        // A rider without results yet has no profile; the details are kept for when results arrive. The name and
        // visibility match what the Statistics processor gives a new owner.
        await profiles.EnsureAsync(rider, ProfileNames.Placeholder(rider), isPublic: true, cancellationToken);
        await storage.Set<StatsProfile>().Where(profile => profile.UserId == rider)
            .ExecuteUpdateAsync(set => set
                .SetProperty(profile => profile.BirthDate, request.BirthDate)
                .SetProperty(profile => profile.Gender, request.Gender)
                .SetProperty(profile => profile.ShowBirthday, request.ShowBirthday), cancellationToken);
        await StatsProfileEndpoints.EvictPublicLeaderboardsAsync(cache, invalidation, loggerFactory);
        return TypedResults.Ok(new RankingProfileDTO(request.BirthDate, request.Gender, request.ShowBirthday));
    }
}
