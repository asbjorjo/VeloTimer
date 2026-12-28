using Microsoft.AspNetCore.Antiforgery;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>Every challenge BFF route: antiforgery on writes, never cached, and problems with the API's <c>code</c> and <c>errors</c>.</summary>
internal static class ChallengeBffGuard
{
    internal static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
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
