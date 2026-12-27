using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// The riders' challenge routes for WebAssembly rendering, relayed to the Challenges API with the user's token. Any
/// signed-in user; the API decides what a coach may read.
/// </summary>
internal static class ChallengeBffEndpoints
{
    internal static void MapChallengeBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var riders = endpoints.MapGroup("/api/challenges").RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme
        }).ExcludeFromDescription();
        riders.AddEndpointFilter(ChallengeBffGuard.InvokeAsync);
        riders.MapGet("", (IChallengesService challenges, CancellationToken ct) => challenges.ListAsync(ct));
        riders.MapGet("/me/challenges", (IChallengesService challenges, CancellationToken ct) => challenges.ListTakingPartAsync(null, ct));
        riders.MapGet("/me/trophies", (IChallengesService challenges, CancellationToken ct) => challenges.ListTrophiesAsync(null, ct));
        riders.MapGet("/riders/{riderId:guid}/challenges", (Guid riderId, IChallengesService challenges, CancellationToken ct) => challenges.ListTakingPartAsync(riderId, ct));
        riders.MapGet("/riders/{riderId:guid}/trophies", (Guid riderId, IChallengesService challenges, CancellationToken ct) => challenges.ListTrophiesAsync(riderId, ct));
        var item = riders.MapGroup("/{id:guid}");
        item.MapGet("", (Guid id, IChallengesService challenges, CancellationToken ct) => challenges.GetAsync(id, ct));
        item.MapGet("/ranking", (Guid id, IChallengesService challenges, CancellationToken ct) => challenges.GetRankingAsync(id, ct));
        item.MapPut("/participation", (Guid id, IChallengesService challenges, CancellationToken ct) => challenges.JoinAsync(id, ct));
        item.MapDelete("/participation", (Guid id, IChallengesService challenges, CancellationToken ct) => challenges.LeaveAsync(id, ct));
        var team = item.MapGroup("/team");
        team.MapGet("", (Guid id, IChallengesService challenges, CancellationToken ct) => challenges.GetTeamAsync(id, ct));
        team.MapPost("", (Guid id, ChallengeTeamNameRequest body, IChallengesService challenges, CancellationToken ct) => challenges.CreateTeamAsync(id, body, ct));
        team.MapPut("", (Guid id, ChallengeTeamNameRequest body, IChallengesService challenges, CancellationToken ct) => challenges.RenameTeamAsync(id, body, ct));
        team.MapDelete("", async (Guid id, IChallengesService challenges, CancellationToken ct) =>
        {
            await challenges.LeaveTeamAsync(id, ct);
            return Results.NoContent();
        });
        team.MapPost("/preview", (Guid id, ChallengeTeamTokenRequest body, IChallengesService challenges, CancellationToken ct) => challenges.PreviewTeamAsync(id, body, ct));
        team.MapPost("/join", (Guid id, ChallengeTeamTokenRequest body, IChallengesService challenges, CancellationToken ct) => challenges.JoinTeamAsync(id, body, ct));
        team.MapPost("/invite", (Guid id, IChallengesService challenges, CancellationToken ct) => challenges.ReplaceTeamInviteAsync(id, ct));
        team.MapDelete("/members/{memberId:guid}", (Guid id, Guid memberId, IChallengesService challenges, CancellationToken ct) => challenges.RemoveTeamMemberAsync(id, memberId, ct));
    }
}
