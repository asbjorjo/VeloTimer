using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Services;
using HttpValidationProblemDetails = VeloTime.Module.Challenges.Client.HttpValidationProblemDetails;
using ProblemDetails = VeloTime.Module.Challenges.Client.ProblemDetails;

namespace VeloTime.WebUI.Mud.Challenges;

/// <summary>Turns the generated client's failures into <see cref="ChallengeUiException"/>, as the browser sees them.</summary>
internal static class ChallengeCalls
{
    internal static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (ApiException<HttpValidationProblemDetails> exception)
        {
            throw new ChallengeUiException(exception.StatusCode, exception.Result.Code ?? ChallengeErrorCodes.Invalid,
                exception.Result.Errors?.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        }
        catch (ApiException<ProblemDetails> exception)
        {
            throw new ChallengeUiException(exception.StatusCode, exception.Result.Code ?? ChallengeUiCodes.ForStatus(exception.StatusCode));
        }
        catch (ApiException exception)
        {
            throw new ChallengeUiException(exception.StatusCode is >= 400 and <= 599 ? exception.StatusCode : 503, ChallengeUiCodes.ForStatus(exception.StatusCode));
        }
        // ExecutionRejectedException: the client's resilience gave up, by its timeout or its circuit breaker.
        catch (Exception exception) when (exception is HttpRequestException or Polly.ExecutionRejectedException
            or TaskCanceledException { InnerException: TimeoutException })
        {
            throw new ChallengeUiException(503, ChallengeErrorCodes.DependencyUnavailable);
        }
    }
}
