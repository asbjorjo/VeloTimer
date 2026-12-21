using ModelContextProtocol;
using StatisticsApiException = VeloTime.Module.Statistics.Client.ApiException;
using FacilitiesApiException = VeloTime.Module.Facilities.Client.ApiException;
using ConditionsApiException = VeloTime.Module.Conditions.Client.ApiException;

namespace VeloTime.Mcp;

/// <summary>
/// Runs one API call for a tool and turns the API's refusals into tool errors the assistant can explain to the user.
/// The messages never echo the API's response body.
/// </summary>
public static class McpCalls
{
    public static async Task<string> Json<T>(Func<Task<T>> call)
    {
        try
        {
            return McpJson.Write(await call());
        }
        catch (Exception exception) when (StatusOf(exception) is { } status)
        {
            throw new McpException(Message(status));
        }
    }

    /// <summary>The call's result, or null when the API answers 404 or 204 (nothing there).</summary>
    public static async Task<T?> Optional<T>(Func<Task<T>> call) where T : class
    {
        try
        {
            return await call();
        }
        catch (Exception exception) when (StatusOf(exception) is 404 or 204)
        {
            return null;
        }
        catch (Exception exception) when (StatusOf(exception) is { } status)
        {
            throw new McpException(Message(status));
        }
    }

    public static async Task<T> Required<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception exception) when (StatusOf(exception) is { } status)
        {
            throw new McpException(Message(status));
        }
    }

    internal static int? StatusOf(Exception exception) => exception switch
    {
        StatisticsApiException e => e.StatusCode,
        FacilitiesApiException e => e.StatusCode,
        ConditionsApiException e => e.StatusCode,
        // Keycloak could not swap the caller's token for an API token: the same as a service being down.
        ApiTokenUnavailableException { SignInAgain: true } => 440,
        ApiTokenUnavailableException => 503,
        _ => null,
    };

    internal static string Message(int status) => status switch
    {
        400 => "VeloTime rejected the request: check the ids, dates and limits.",
        401 => "The personal access token is not valid any more. Make a new one under Account, Security on VeloTime.",
        // Not an HTTP answer from the APIs: Keycloak refused the exchange because the sign-in has ended.
        440 => "The VeloTime sign-in has ended. Sign in to VeloTime again in your assistant's connector settings.",
        402 => "That track's results are not published on VeloTime.",
        403 => "No access: a rider's data is readable only by the rider and coaches the rider has invited, with a token that allows AI assistants.",
        404 => "Not found on VeloTime.",
        429 => "Too many requests to VeloTime; wait a little and try again.",
        >= 200 and < 300 => "VeloTime answered in a form this server could not read; try again later.",
        _ => $"VeloTime could not answer right now (HTTP {status}); try again later.",
    };
}
