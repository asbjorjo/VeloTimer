using Microsoft.AspNetCore.Antiforgery;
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
        admin.AddEndpointFilter(Guard);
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
        item.MapPost("/copy", async (Guid id, IChallengesAdministrationService challenges, CancellationToken ct) =>
            Created(await challenges.CopyAsync(id, ct)));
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
    }

    private static IResult Created(ChallengeAdministrationDTO challenge) => Results.Created($"{Root}/{challenge.Id}", challenge);

    private static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            if (!HttpMethods.IsGet(http.Request.Method))
                await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            return await next(context);
        }
        catch (AntiforgeryValidationException) { return Problem(400, ChallengeUiCodes.RequestFailed); }
        catch (ChallengeUiException e) when (e.Status == 400 && e.Errors.Count > 0)
        {
            return Results.ValidationProblem(e.Errors.ToDictionary(), statusCode: 400, extensions: new Dictionary<string, object?> { ["code"] = e.Code });
        }
        catch (ChallengeUiException e) { return Problem(e.Status, e.Code); }
        catch (Exception e) when (e is HttpRequestException or TimeoutException)
        { return Problem(503, ChallengeErrorCodes.DependencyUnavailable); }
        catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested)
        { return Problem(503, ChallengeErrorCodes.DependencyUnavailable); }
    }

    private static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}
