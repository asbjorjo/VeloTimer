using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// The challenge admin routes for WebAssembly rendering, relayed to the Challenges admin API with the user's token.
/// Cookie-authenticated, <c>Challenges.Admin</c>, antiforgery on writes, never cached. Problems keep the API's
/// <c>code</c> and validation <c>errors</c>.
/// </summary>
internal static class ChallengeAdministrationBffEndpoints
{
    internal const string Root = "/api/admin/challenges";

    internal static void MapChallengeAdministrationBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup(Root).RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme,
            Policy = AccessPolicies.Challenges
        }).ExcludeFromDescription();
        admin.AddEndpointFilter(ChallengeBffGuard.InvokeAsync);
        admin.MapGet("", (IChallengesAdministrationService challenges, CancellationToken ct) => challenges.ListAsync(ct));
        admin.MapPost("", async (ChallengeDraftDTO body, IChallengesAdministrationService challenges, CancellationToken ct) =>
            Created(await challenges.CreateAsync(body, ct)));
        var item = admin.MapGroup("/{id:guid}");
        item.MapGet("", (Guid id, IChallengesAdministrationService challenges, CancellationToken ct) => challenges.GetAsync(id, ct));
        item.MapPut("", (Guid id, UpdateChallengeRequest body, IChallengesAdministrationService challenges, CancellationToken ct) =>
            challenges.UpdateAsync(id, body, ct));
        item.MapDelete("", async (Guid id, IChallengesAdministrationService challenges, CancellationToken ct) =>
        {
            await challenges.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        item.MapPost("/copy", async (Guid id, IChallengesAdministrationService challenges, CancellationToken ct, bool teams = false) =>
            Created(await challenges.CopyAsync(id, teams, ct)));
        foreach (var action in Enum.GetValues<ChallengeAdminAction>())
            item.MapPost("/" + action.ToString().ToLowerInvariant(),
                (Guid id, ChallengeActionRequest body, IChallengesAdministrationService challenges, CancellationToken ct) =>
                    challenges.ActAsync(id, action, body, ct));
        item.MapGet("/standings", (Guid id, IChallengesAdministrationService challenges, CancellationToken ct) => challenges.GetStandingsAsync(id, ct));
        item.MapGet("/trophies", (Guid id, IChallengesAdministrationService challenges, CancellationToken ct) => challenges.ListTrophiesAsync(id, ct));
        item.MapPost("/trophies/{trophyId:guid}/withdraw",
            async (Guid id, Guid trophyId, WithdrawTrophyRequest body, IChallengesAdministrationService challenges, CancellationToken ct) =>
            {
                await challenges.WithdrawTrophyAsync(id, trophyId, body, ct);
                return Results.NoContent();
            });
        item.MapGet("/history", (Guid id, IChallengesAdministrationService challenges, CancellationToken ct) => challenges.GetHistoryAsync(id, ct));
        var teams = item.MapGroup("/teams");
        teams.MapGet("", (Guid id, IChallengesAdministrationService challenges, CancellationToken ct) => challenges.GetTeamsAsync(id, ct));
        teams.MapPost("", (Guid id, ChallengeTeamNameRequest body, IChallengesAdministrationService challenges, CancellationToken ct) =>
            challenges.CreateTeamAsync(id, body, ct));
        teams.MapPut("/{teamId:guid}", (Guid id, Guid teamId, ChallengeTeamNameRequest body, IChallengesAdministrationService challenges, CancellationToken ct) =>
            challenges.RenameTeamAsync(id, teamId, body, ct));
        teams.MapDelete("/{teamId:guid}", (Guid id, Guid teamId, IChallengesAdministrationService challenges, CancellationToken ct) =>
            challenges.RemoveTeamAsync(id, teamId, ct));
        teams.MapPut("/riders/{participantId:guid}",
            (Guid id, Guid participantId, MoveChallengeRiderRequest body, IChallengesAdministrationService challenges, CancellationToken ct) =>
                challenges.MoveRiderAsync(id, participantId, body, ct));
    }

    private static IResult Created(ChallengeAdministrationDTO challenge) => Results.Created($"{Root}/{challenge.Id}", challenge);
}
