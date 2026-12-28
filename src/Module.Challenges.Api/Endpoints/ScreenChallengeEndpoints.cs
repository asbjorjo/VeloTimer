using Microsoft.AspNetCore.Http.HttpResults;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;

namespace VeloTime.Module.Challenges.Api.Endpoints;

/// <summary>
/// What an info screen shows of a challenge. Displays reads it without a token, as it reads Statistics, and decides who may
/// open the screen. It names riders, so it must stay inside the cluster: this API has no gateway route (a chart test keeps
/// it so), and the WebUI does not relay it.
/// </summary>
internal static class ScreenChallengeEndpoints
{
    internal static void MapScreenChallengeEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet(ChallengeRoutes.Screen, Get).WithTags("Challenges").AllowAnonymous()
            .AddEndpointFilter(ChallengeProblemFilter.InvokeAsync).WithName("GetScreenChallenge")
            .WithSummary("Get a challenge as an info screen at the facility shows it; inside the cluster only")
            .ProducesValidationProblem().ProducesProblem(404).ProducesProblem(503);

    private static async Task<Results<Ok<ScreenChallengeDTO>, ValidationProblem>> Get(Guid facilityId, Guid id, int rows, bool? teams, ScreenChallengeService service,
        CancellationToken ct) =>
        rows is < 1 or > ChallengeLimits.MaximumScreenRows
            ? TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["rows"] = [ChallengeFieldCodes.Invalid] },
                extensions: new Dictionary<string, object?> { ["code"] = ChallengeErrorCodes.Invalid })
            : TypedResults.Ok(await service.GetAsync(facilityId, id, rows, teams == true, ct));
}
