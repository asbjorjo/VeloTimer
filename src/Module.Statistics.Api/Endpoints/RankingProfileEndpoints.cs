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
/// The signed-in rider's ranking details (docs/ranking-groups-plan.md): birth year and gender category for gendered
/// and age-grouped rankings. Only the rider reads or writes them; no other route returns them.
/// </summary>
internal static class RankingProfileEndpoints
{
    internal static void MapRankingProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization().WithTags(["RiderSessions"]);
        me.MapGet("/ranking-profile", Get).WithName("GetOwnRankingProfile")
            .WithSummary("Get the signed-in rider's birth year and gender category for rankings; both null when unset")
            .Produces<RankingProfileDTO>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
        me.MapPut("/ranking-profile", Save).WithName("SaveOwnRankingProfile")
            .WithSummary("Replace the signed-in rider's birth year and gender category for rankings; null clears a value")
            .Produces<RankingProfileDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<Ok<RankingProfileDTO>, ForbidHttpResult>> Get(ClaimsPrincipal user, HttpContext http,
        StatisticsDbContext storage, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        http.Response.Headers.CacheControl = "no-store";
        var profile = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => profile.UserId == rider)
            .Select(profile => new RankingProfileDTO(profile.BirthYear, profile.Gender))
            .SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(profile ?? new RankingProfileDTO(null, null));
    }

    private static async Task<Results<Ok<RankingProfileDTO>, ValidationProblem, ForbidHttpResult>> Save(
        RankingProfileDTO request, ClaimsPrincipal user, HttpContext http, StatisticsDbContext storage,
        StatsProfileCreationService profiles, HybridCache cache, ICacheInvalidationOperations invalidation,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (AdministrationAuthorization.UserId(user) is not { } rider) return TypedResults.Forbid();
        var year = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().Year;
        var errors = new Dictionary<string, string[]>();
        if (!RankingGroups.IsBirthYear(request.BirthYear, year))
            errors["birthYear"] = [$"Enter a birth year from {RankingGroups.MinBirthYear} to {year}, or leave it empty."];
        if (request.Gender is not null && !RankingGroups.IsGender(request.Gender))
            errors["gender"] = ["Select Female or Male, or leave it empty."];
        if (errors.Count != 0) return TypedResults.ValidationProblem(errors);

        // A rider without results yet has no profile; the details are kept for when results arrive. The name and
        // visibility match what the Statistics processor gives a new owner.
        await profiles.EnsureAsync(rider, $"Rider {rider:D}", isPublic: true, cancellationToken);
        await storage.Set<StatsProfile>().Where(profile => profile.UserId == rider)
            .ExecuteUpdateAsync(set => set
                .SetProperty(profile => profile.BirthYear, request.BirthYear)
                .SetProperty(profile => profile.Gender, request.Gender), cancellationToken);
        await StatsProfileEndpoints.EvictPublicLeaderboardsAsync(cache, invalidation, loggerFactory);
        return TypedResults.Ok(new RankingProfileDTO(request.BirthYear, request.Gender));
    }
}
