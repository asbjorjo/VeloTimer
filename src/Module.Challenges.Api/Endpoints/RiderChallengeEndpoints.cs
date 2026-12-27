using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Common;

namespace VeloTime.Module.Challenges.Api.Endpoints;

/// <summary>
/// Challenges for any signed-in rider. The rider is always the token's subject; the <c>/riders/{riderId}</c> routes also
/// answer a coach holding <c>rider.view</c> on that rider.
/// </summary>
internal static class RiderChallengeEndpoints
{
    internal static void MapRiderChallengeEndpoints(this IEndpointRouteBuilder app)
    {
        var riders = app.MapGroup(ChallengeRoutes.Riders).WithTags("Challenges").RequireAuthorization()
            .AddEndpointFilter(ChallengeProblemFilter.InvokeAsync).ProducesProblem(401).ProducesProblem(403);
        riders.MapGet("", List).WithName("BrowseChallenges").WithSummary("List the challenges riders can see, the one that ends last first")
            .ProducesProblem(503);
        riders.MapGet("/me/challenges", Mine).WithName("ListOwnChallenges")
            .WithSummary("List the challenges the caller takes part in that are not final, the one that ends first first").ProducesProblem(503);
        riders.MapGet("/me/trophies", Trophies).WithName("ListOwnTrophies").WithSummary("List the caller's trophies, latest first");
        riders.MapGet("/riders/{riderId:guid}/challenges", OfRider).WithName("ListRiderChallenges")
            .WithSummary("List the challenges a rider takes part in, for the rider and their coaches").ProducesProblem(503);
        riders.MapGet("/riders/{riderId:guid}/trophies", TrophiesOfRider).WithName("ListRiderTrophies")
            .WithSummary("List a rider's trophies, for the rider and their coaches");
        var item = riders.MapGroup("/{id:guid}").ProducesProblem(404).ProducesProblem(503);
        item.MapGet("", Get).WithName("GetRiderChallenge").WithSummary("Get a challenge with the caller's own progress");
        item.MapGet("/ranking", Ranking).WithName("GetChallengeRanking")
            .WithSummary($"Get the current standing or the final result without riders' ids, at most {ChallengeLimits.MaximumStandingRows} riders");
        item.MapPut("/participation", Join).WithName("JoinChallenge")
            .WithSummary("Join a challenge that has not ended; everything ridden in its period counts").ProducesProblem(409);
        item.MapDelete("/participation", Leave).WithName("LeaveChallenge").WithSummary("Leave a challenge whose result is not final").ProducesProblem(409);
        var team = item.MapGroup("/team");
        team.MapGet("", Team).WithName("GetOwnTeam").WithSummary("Get the caller's team with its members");
        team.MapPost("", CreateTeam).WithName("CreateTeam").WithSummary("Make a team before the start, as its captain; joins the challenge too")
            .ProducesValidationProblem().ProducesProblem(409);
        team.MapPut("", RenameTeam).WithName("RenameTeam").WithSummary("Rename the caller's team before the start (captain only)")
            .ProducesValidationProblem().ProducesProblem(409);
        team.MapDelete("", LeaveTeam).WithName("LeaveTeam").WithSummary("Leave the team before the start and stay in the challenge").ProducesProblem(409);
        team.MapPost("/preview", PreviewTeam).WithName("PreviewTeam").WithSummary("Get the team an invite link leads to").ProducesProblem(409);
        team.MapPost("/join", JoinTeam).WithName("JoinTeam").WithSummary("Join a team by its invite link before the start; joins the challenge too").ProducesProblem(409);
        team.MapPost("/invite", ReplaceInvite).WithName("ReplaceTeamInvite").WithSummary("Replace the invite link before the start (captain only)").ProducesProblem(409);
        team.MapDelete("/members/{memberId:guid}", RemoveMember).WithName("RemoveTeamMember")
            .WithSummary("Take a member out of the team before the start and replace the invite link (captain only)").ProducesProblem(409);
    }

    private static async Task<Ok<IReadOnlyList<RiderChallengeDTO>>> List(Guid? facilityId, RiderChallengeService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.ListAsync(Rider(user), facilityId, ct));

    private static async Task<Ok<IReadOnlyList<RiderChallengeDTO>>> Mine(RiderChallengeService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.MineAsync(Rider(user), ct));

    private static async Task<Ok<IReadOnlyList<RiderTrophyDTO>>> Trophies(RiderChallengeService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.TrophiesAsync(Rider(user), ct));

    private static async Task<Ok<IReadOnlyList<RiderChallengeDTO>>> OfRider(Guid riderId, RiderChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct)
    {
        await RequireViewAsync(riderId, user, access, ct);
        return TypedResults.Ok(await service.MineAsync(riderId, ct));
    }

    private static async Task<Ok<IReadOnlyList<RiderTrophyDTO>>> TrophiesOfRider(Guid riderId, RiderChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct)
    {
        await RequireViewAsync(riderId, user, access, ct);
        return TypedResults.Ok(await service.TrophiesAsync(riderId, ct));
    }

    private static async Task<Ok<RiderChallengeDTO>> Get(Guid id, RiderChallengeService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.GetAsync(id, Rider(user), ct));

    private static async Task<Ok<ChallengeRankingDTO>> Ranking(Guid id, RiderChallengeService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.RankingAsync(id, Rider(user), ct));

    private static async Task<Ok<RiderChallengeDTO>> Join(Guid id, RiderChallengeService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.JoinAsync(id, Rider(user), ct));

    private static async Task<Ok<RiderChallengeDTO>> Leave(Guid id, RiderChallengeService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.LeaveAsync(id, Rider(user), ct));

    private static async Task<Ok<ChallengeTeamDTO>> Team(Guid id, RiderTeamService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.GetAsync(id, Rider(user), ct));

    private static async Task<Ok<ChallengeTeamDTO>> CreateTeam(Guid id, ChallengeTeamNameRequest request, RiderTeamService service, ClaimsPrincipal user,
        CancellationToken ct) => TypedResults.Ok(await service.CreateAsync(id, Rider(user), request.Name, ct));

    private static async Task<Ok<ChallengeTeamDTO>> RenameTeam(Guid id, ChallengeTeamNameRequest request, RiderTeamService service, ClaimsPrincipal user,
        CancellationToken ct) => TypedResults.Ok(await service.RenameAsync(id, Rider(user), request.Name, ct));

    private static async Task<NoContent> LeaveTeam(Guid id, RiderTeamService service, ClaimsPrincipal user, CancellationToken ct)
    {
        await service.LeaveAsync(id, Rider(user), ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<ChallengeTeamInviteDTO>> PreviewTeam(Guid id, ChallengeTeamTokenRequest request, RiderTeamService service, ClaimsPrincipal user,
        CancellationToken ct)
    {
        Rider(user);
        return TypedResults.Ok(await service.InviteAsync(id, request.Token, ct));
    }

    private static async Task<Ok<ChallengeTeamDTO>> JoinTeam(Guid id, ChallengeTeamTokenRequest request, RiderTeamService service, ClaimsPrincipal user,
        CancellationToken ct) => TypedResults.Ok(await service.JoinAsync(id, Rider(user), request.Token, ct));

    private static async Task<Ok<ChallengeTeamDTO>> ReplaceInvite(Guid id, RiderTeamService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.ReplaceInviteAsync(id, Rider(user), ct));

    private static async Task<Ok<ChallengeTeamDTO>> RemoveMember(Guid id, Guid memberId, RiderTeamService service, ClaimsPrincipal user, CancellationToken ct) =>
        TypedResults.Ok(await service.RemoveMemberAsync(id, Rider(user), memberId, ct));

    /// <summary>The signed-in rider. Service accounts ride nothing.</summary>
    private static Guid Rider(ClaimsPrincipal user) =>
        !AdministrationAuthorization.IsServiceAccount(user) && AdministrationAuthorization.UserId(user) is { } rider ? rider : throw Forbidden();

    private static async Task RequireViewAsync(Guid riderId, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        if (Rider(user) == riderId) return;
        if (!(await access.GetAsync(user, ct)).HasGrantOn(AccessPermissions.RiderView, AccessScope.Rider(riderId))) throw Forbidden();
    }

    private static ChallengeException Forbidden() => new(403, ChallengeErrorCodes.Forbidden);
}
