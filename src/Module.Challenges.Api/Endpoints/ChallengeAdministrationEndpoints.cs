using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Common;

namespace VeloTime.Module.Challenges.Api.Endpoints;

/// <summary>
/// Admins run challenges here. <c>Challenges.Admin</c> opens the routes for <c>challenges.manage</c> anywhere; the
/// service then checks every facility the challenge counts.
/// </summary>
internal static class ChallengeAdministrationEndpoints
{
    internal static void MapChallengeAdministrationEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup(ChallengeRoutes.Administration).WithTags("ChallengesAdministration")
            .RequireAuthorization(AccessPolicies.Challenges).AddEndpointFilter(ChallengeProblemFilter.InvokeAsync)
            .ProducesProblem(401).ProducesProblem(403);
        admin.MapGet("", List).WithName("ListChallenges").WithSummary("List the challenges the caller runs, newest period first");
        admin.MapPost("", Create).WithName("CreateChallenge").WithSummary("Create a draft challenge")
            .ProducesValidationProblem().ProducesProblem(503);
        var item = admin.MapGroup("/{id:guid}").ProducesProblem(404);
        item.MapGet("", Get).WithName("GetChallenge").WithSummary("Get a challenge with its settings and progress");
        item.MapPut("", Update).WithName("UpdateChallenge")
            .WithSummary("Change a challenge; once it has started, only its texts and settling time")
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        item.MapDelete("", Delete).WithName("DeleteChallenge").WithSummary("Delete a draft").ProducesProblem(409);
        item.MapPost("/copy", Copy).WithName("CopyChallenge").WithSummary("Create a draft with the same settings")
            .ProducesValidationProblem().ProducesProblem(503);
        item.MapPost("/publish", Publish).WithName("PublishChallenge")
            .WithSummary("Publish a draft; it starts by itself, at once when its period has begun")
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        item.MapPost("/cancel", Cancel).WithName("CancelChallenge").WithSummary("Cancel a published challenge that is not final; no trophies are given")
            .ProducesValidationProblem().ProducesProblem(409);
        item.MapPost("/hold", Hold).WithName("HoldChallenge").WithSummary("Keep the result from becoming final").ProducesValidationProblem().ProducesProblem(409);
        item.MapPost("/release", Release).WithName("ReleaseChallenge").WithSummary("Let a held result become final").ProducesValidationProblem().ProducesProblem(409);
        item.MapPost("/finish", Finish).WithName("FinishChallenge")
            .WithSummary("End the settling early: the result becomes final from a fresh reading, within a minute unless corrections are queued")
            .ProducesValidationProblem().ProducesProblem(409);
        item.MapPost("/archive", Archive).WithName("ArchiveChallenge").WithSummary("Take a final or cancelled challenge out of the lists").ProducesProblem(409);
        item.MapPost("/restore", Restore).WithName("RestoreChallenge").WithSummary("Put an archived challenge back in the lists").ProducesProblem(409);
        item.MapGet("/standings", Standings).WithName("GetChallengeStandings")
            .WithSummary($"Get the current standing or the final result, at most {ChallengeLimits.MaximumStandingRows} riders").ProducesProblem(503);
        item.MapGet("/trophies", Trophies).WithName("ListChallengeTrophies").WithSummary("List the trophies the challenge gave, withdrawn ones included")
            .ProducesProblem(503);
        item.MapPost("/trophies/{trophyId:guid}/withdraw", Withdraw).WithName("WithdrawChallengeTrophy")
            .WithSummary("Withdraw a trophy, with a reason (platform admins only)").ProducesValidationProblem().ProducesProblem(409);
        item.MapGet("/teams", Teams).WithName("ListChallengeTeams").WithSummary("Get the teams and everyone who has joined").ProducesProblem(503);
        item.MapPost("/teams", CreateTeam).WithName("CreateChallengeTeam").WithSummary("Make an empty team, until the result is final")
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        item.MapPut("/teams/{teamId:guid}", RenameTeam).WithName("RenameChallengeTeam").WithSummary("Rename a team, also once the result is final")
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        item.MapDelete("/teams/{teamId:guid}", RemoveTeam).WithName("RemoveChallengeTeam")
            .WithSummary("Remove a team, until the result is final; its members stay in the challenge").ProducesProblem(409).ProducesProblem(503);
        item.MapPut("/teams/riders/{participantId:guid}", MoveRider).WithName("MoveChallengeRider")
            .WithSummary("Put a rider in a team or take them out of it, until the result is final; their whole score moves along")
            .ProducesProblem(409).ProducesProblem(503);
        item.MapGet("/history", History).WithName("GetChallengeHistory").WithSummary("Get what happened to the challenge, newest first");
    }

    private static async Task<Ok<IReadOnlyList<ChallengeSummaryDTO>>> List(Guid? facilityId, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) => TypedResults.Ok(await service.ListAsync(await AccessOf(user, access, ct), facilityId, ct));

    private static async Task<Created<ChallengeAdministrationDTO>> Create(ChallengeDraftDTO request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        Created(await service.CreateAsync(request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Get(Guid id, ChallengeService service, ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken ct) => TypedResults.Ok(await service.GetAsync(id, await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Update(Guid id, UpdateChallengeRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.UpdateAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<NoContent> Delete(Guid id, ChallengeService service, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct)
    {
        await service.DeleteAsync(id, await AccessOf(user, access, ct), ct);
        return TypedResults.NoContent();
    }

    private static async Task<Created<ChallengeAdministrationDTO>> Copy(Guid id, ChallengeService service, ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken ct, bool teams = false) => Created(await service.CopyAsync(id, teams, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Publish(Guid id, ChallengeActionRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.PublishAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Cancel(Guid id, ChallengeActionRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.CancelAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Hold(Guid id, ChallengeActionRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.HoldAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Release(Guid id, ChallengeActionRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.ReleaseAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Finish(Guid id, ChallengeActionRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.FinishAsync(id, request, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Archive(Guid id, ChallengeActionRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.ArchiveAsync(id, request, archive: true, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeAdministrationDTO>> Restore(Guid id, ChallengeActionRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        TypedResults.Ok(await service.ArchiveAsync(id, request, archive: false, user.Author(), await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeStandingsDTO>> Standings(Guid id, ChallengeService service, ClaimsPrincipal user, IAccessSnapshotResolver access,
        CancellationToken ct) => TypedResults.Ok(await service.StandingsAsync(id, await AccessOf(user, access, ct), ct));

    private static async Task<Ok<IReadOnlyList<ChallengeTrophyDTO>>> Trophies(Guid id, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) => TypedResults.Ok(await service.TrophiesAsync(id, await AccessOf(user, access, ct), ct));

    private static async Task<NoContent> Withdraw(Guid id, Guid trophyId, WithdrawTrophyRequest request, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct)
    {
        await service.WithdrawTrophyAsync(id, trophyId, request, user.Author(), await AccessOf(user, access, ct), ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<IReadOnlyList<ChallengeHistoryEntryDTO>>> History(Guid id, ChallengeService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) => TypedResults.Ok(await service.HistoryAsync(id, await AccessOf(user, access, ct), ct));

    private static async Task<Ok<ChallengeTeamsAdministrationDTO>> Teams(Guid id, TeamAdministrationService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) => TypedResults.Ok(await service.GetAsync(id, await AccessOf(user, access, ct), ct));

    private static Task<Ok<ChallengeTeamsAdministrationDTO>> CreateTeam(Guid id, ChallengeTeamNameRequest request, TeamAdministrationService service,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        ChangeTeams(id, service, user, access, by => service.CreateAsync(id, request.Name, user.Author(), by, ct), ct);

    private static Task<Ok<ChallengeTeamsAdministrationDTO>> RenameTeam(Guid id, Guid teamId, ChallengeTeamNameRequest request, TeamAdministrationService service,
        ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        ChangeTeams(id, service, user, access, by => service.RenameAsync(id, teamId, request.Name, user.Author(), by, ct), ct);

    private static Task<Ok<ChallengeTeamsAdministrationDTO>> RemoveTeam(Guid id, Guid teamId, TeamAdministrationService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, CancellationToken ct) =>
        ChangeTeams(id, service, user, access, by => service.RemoveAsync(id, teamId, user.Author(), by, ct), ct);

    private static Task<Ok<ChallengeTeamsAdministrationDTO>> MoveRider(Guid id, Guid participantId, MoveChallengeRiderRequest request,
        TeamAdministrationService service, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        ChangeTeams(id, service, user, access, by => service.MoveAsync(id, participantId, request.TeamId, user.Author(), by, ct), ct);

    private static async Task<Ok<ChallengeTeamsAdministrationDTO>> ChangeTeams(Guid id, TeamAdministrationService service, ClaimsPrincipal user,
        IAccessSnapshotResolver access, Func<ChallengeAccess, Task> change, CancellationToken ct)
    {
        var by = await AccessOf(user, access, ct);
        await change(by);
        return TypedResults.Ok(await service.GetAsync(id, by, ct));
    }

    private static Created<ChallengeAdministrationDTO> Created(ChallengeAdministrationDTO challenge) =>
        TypedResults.Created(ChallengeRoutes.Path(challenge.Id), challenge);

    private static async Task<ChallengeAccess> AccessOf(ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken ct) =>
        new((await access.GetAsync(user, ct)).ObjectsWith(AccessPermissions.ChallengesManage, AccessObjectTypes.Facility));

    /// <summary>Who did it: the Keycloak username, else name, else subject.</summary>
    private static string? Author(this ClaimsPrincipal user)
    {
        var author = user.FindFirst("preferred_username")?.Value ?? user.FindFirst("name")?.Value ?? user.FindFirst("sub")?.Value;
        return author is { Length: > 200 } ? author[..200] : author;
    }
}
