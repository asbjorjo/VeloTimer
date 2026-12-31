using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Service;

namespace VeloTime.Module.Access.Api.Endpoints;

/// <summary>Riding teams (api/access-contract.md "Riding teams"). The service checks that the caller is in the team.</summary>
public static class RidingTeamEndpoints
{
    public static void MapRidingTeamEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("").WithTags("Access").AddEndpointFilter(AccessEndpoints.Problems).RequireAuthorization()
            .ProducesProblem(401).ProducesProblem(403);

        api.MapGet(AccessRoutes.Teams, List).WithName("ListMyRidingTeams")
            .WithSummary("The teams the caller rides in or coaches, by name");
        api.MapPost(AccessRoutes.Teams, Create).WithName("CreateRidingTeam")
            .WithSummary("Creates a team the caller manages, as one of its riders or as a coach").ProducesProblem(400).ProducesProblem(409);
        api.MapPost(AccessRoutes.TeamInvitePreview, Preview).WithName("PreviewRidingTeamInvite")
            .WithSummary("What a team link offers, for the person to confirm").ProducesProblem(404);
        api.MapPost(AccessRoutes.TeamInviteAccept, Accept).WithName("AcceptRidingTeamInvite")
            .WithSummary("Joins the team of a link as the caller, or changes the caller's role in it").ProducesProblem(404).ProducesProblem(409);
        api.MapGet(AccessRoutes.Team, Get).WithName("GetRidingTeam")
            .WithSummary("One team with its people. 404 for anyone who is not in it, platform admins included").ProducesProblem(404);
        api.MapPut(AccessRoutes.Team, Rename).WithName("RenameRidingTeam")
            .WithSummary("Renames a team (its managers)").ProducesProblem(400).ProducesProblem(404);
        api.MapDelete(AccessRoutes.Team, Delete).WithName("DeleteRidingTeam")
            .WithSummary("Deletes a team (its managers); nobody shares with it any more").ProducesProblem(404);
        api.MapPost(AccessRoutes.TeamLink, ReplaceLink).WithName("ReplaceRidingTeamLink")
            .WithSummary("Makes a new link for riders or coaches (managers); the old one stops working").ProducesProblem(400).ProducesProblem(404);
        api.MapPut(AccessRoutes.TeamPerson, SetManager).WithName("SetRidingTeamManager")
            .WithSummary("Makes someone in the team a manager of it, or takes that away (managers)").ProducesProblem(404).ProducesProblem(409);
        api.MapPut(AccessRoutes.TeamPower, SharePower).WithName("ShareRidingTeamPower")
            .WithSummary("The caller, one of the team's riders, starts or stops showing the team their power on the efforts they share").ProducesProblem(404);
        api.MapDelete(AccessRoutes.TeamPerson, Remove).WithName("RemoveRidingTeamPerson")
            .WithSummary("Takes someone out of the team (managers), or the caller themself; their sharing stops at once")
            .ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<Ok<IReadOnlyList<RidingTeamDTO>>> List(ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.ListAsync(AccessEndpoints.Owner(user), ct));

    private static async Task<Created<RidingTeamDTO>> Create(CreateRidingTeamRequest request, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct)
    {
        var team = await teams.CreateAsync(AccessEndpoints.Owner(user), AccessEndpoints.Name(user), request, ct);
        return TypedResults.Created($"{AccessRoutes.Teams}/{team.Id}", team);
    }

    private static async Task<Ok<RidingTeamInviteDTO>> Preview(AccessInviteTokenRequest request, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.PreviewAsync(AccessEndpoints.Owner(user), request.Token, ct));

    private static async Task<Ok<RidingTeamDTO>> Accept(AccessInviteTokenRequest request, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.AcceptAsync(AccessEndpoints.Owner(user), AccessEndpoints.Name(user), request.Token, ct));

    private static async Task<Ok<RidingTeamDTO>> Get(Guid id, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.GetAsync(AccessEndpoints.Owner(user), id, ct));

    private static async Task<Ok<RidingTeamDTO>> Rename(Guid id, RenameRidingTeamRequest request, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.RenameAsync(AccessEndpoints.Owner(user), id, request.Name, ct));

    private static async Task<NoContent> Delete(Guid id, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct)
    {
        await teams.DeleteAsync(AccessEndpoints.Owner(user), id, ct);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<RidingTeamDTO>> ReplaceLink(Guid id, string role, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.ReplaceLinkAsync(AccessEndpoints.Owner(user), id, role, ct));

    private static async Task<Ok<RidingTeamDTO>> SetManager(Guid id, Guid userId, SetRidingTeamManagerRequest request, ClaimsPrincipal user,
        RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.SetManagerAsync(AccessEndpoints.Owner(user), id, userId, request.Manages, ct));

    private static async Task<Ok<RidingTeamDTO>> SharePower(Guid id, ShareRidingTeamPowerRequest request, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct) =>
        TypedResults.Ok(await teams.SharePowerAsync(AccessEndpoints.Owner(user), id, request.Shares, ct));

    private static async Task<NoContent> Remove(Guid id, Guid userId, ClaimsPrincipal user, RidingTeamService teams, CancellationToken ct)
    {
        await teams.RemoveAsync(AccessEndpoints.Owner(user), id, userId, ct);
        return TypedResults.NoContent();
    }
}
