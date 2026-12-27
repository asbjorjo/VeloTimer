using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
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
    }
}
