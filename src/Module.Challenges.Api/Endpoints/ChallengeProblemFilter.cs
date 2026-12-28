using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;

namespace VeloTime.Module.Challenges.Api.Endpoints;

/// <summary>Answers a service's refusal as a problem with a stable <c>code</c>. Nothing from Challenges is stored by browsers.</summary>
internal static class ChallengeProblemFilter
{
    internal static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        try
        {
            return await next(context);
        }
        catch (ChallengeValidationException e)
        {
            return TypedResults.ValidationProblem(e.Errors.ToDictionary(), extensions: Code(ChallengeErrorCodes.Invalid));
        }
        catch (ChallengeException e)
        {
            return TypedResults.Problem(statusCode: e.StatusCode, title: e.Code, extensions: Code(e.Code));
        }
    }

    private static Dictionary<string, object?> Code(string code) => new() { ["code"] = code };
}
