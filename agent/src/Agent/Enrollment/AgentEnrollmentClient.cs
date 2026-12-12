using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.Agent.Enrollment;

/// <summary>
/// The Timing API's enrollment and token routes (<c>POST api/timing/agents/enroll</c> and <c>.../token</c>). The client's
/// base address is <c>Agent:ApiUrl</c>, the VeloTime API root, e.g. <c>https://api.veloti.me/</c>.
/// </summary>
public class AgentEnrollmentClient(HttpClient http)
{
    internal const string EnrollPath = "api/timing/agents/enroll";
    internal const string TokenPath = "api/timing/agents/token";

    public virtual async Task<AgentEnrollmentDTO> EnrollAsync(string enrollmentCode, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(EnrollPath, new AgentEnrollRequest { EnrollmentCode = enrollmentCode }, cancellationToken);
        await ThrowOnErrorAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AgentEnrollmentDTO>(cancellationToken)
            ?? throw new AgentTokenServiceException("The enrollment response was empty.", response.StatusCode);
    }

    public virtual async Task<AgentTokensDTO> GetTokensAsync(string agentSecret, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agentSecret);
        using var response = await http.SendAsync(request, cancellationToken);
        await ThrowOnErrorAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AgentTokensDTO>(cancellationToken)
            ?? throw new AgentTokenServiceException("The token response was empty.", response.StatusCode);
    }

    private static async Task ThrowOnErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = await ReadDetailAsync(response, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new AgentCredentialRefusedException(detail);
        throw new AgentTokenServiceException(
            $"The Timing API answered {(int)response.StatusCode} {response.ReasonPhrase}{(detail is null ? "" : $": {detail}")}",
            response.StatusCode);
    }

    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetail>(cancellationToken);
            return problem?.Detail;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private sealed record ProblemDetail(string? Detail);
}

/// <summary>The Timing API refused the enrollment code or the agent secret (401). Retrying does not help.</summary>
public sealed class AgentCredentialRefusedException(string? detail)
    : Exception(detail ?? "The Timing API refused the agent's credential.");

/// <summary>The token service failed or is not configured yet; retrying later may help.</summary>
public sealed class AgentTokenServiceException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}
