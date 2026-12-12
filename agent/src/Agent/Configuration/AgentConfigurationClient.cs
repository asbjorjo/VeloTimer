using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using VeloTime.Agent.Enrollment;
using VeloTime.Agent.Interface;

namespace VeloTime.Agent.Configuration;

/// <summary>
/// The Timing API's configuration routes for the agent itself, with the agent secret as bearer
/// (<c>api/timing/agents/configuration</c>, <c>.../schema</c>, <c>.../status</c>).
/// </summary>
public class AgentConfigurationClient(HttpClient http)
{
    internal const string ConfigurationPath = "api/timing/agents/configuration";
    internal const string SchemaPath = "api/timing/agents/configuration/schema";
    internal const string StatusPath = "api/timing/agents/configuration/status";

    /// <summary>The saved configuration, or null when it is still <paramref name="knownVersion"/> (304).</summary>
    public virtual async Task<AgentConfigurationV1?> GetAsync(string agentSecret, int? knownVersion, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, ConfigurationPath, agentSecret);
        if (knownVersion is > 0) request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{knownVersion}\""));
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotModified) return null;
        await ThrowOnErrorAsync(response);
        return await response.Content.ReadFromJsonAsync<AgentConfigurationV1>(cancellationToken)
            ?? throw new AgentTokenServiceException("The configuration response was empty.", response.StatusCode);
    }

    public virtual async Task ReportSchemaAsync(string agentSecret, AgentConfigurationSchemaReportV1 report, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Put, SchemaPath, agentSecret);
        request.Content = JsonContent.Create(report);
        using var response = await http.SendAsync(request, cancellationToken);
        await ThrowOnErrorAsync(response);
    }

    public virtual async Task ReportStatusAsync(string agentSecret, AgentConfigurationStatusV1 status, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, StatusPath, agentSecret);
        request.Content = JsonContent.Create(status);
        using var response = await http.SendAsync(request, cancellationToken);
        await ThrowOnErrorAsync(response);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string agentSecret)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agentSecret);
        return request;
    }

    private static async Task ThrowOnErrorAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new AgentCredentialRefusedException(null);
        throw new AgentTokenServiceException(
            $"The Timing API answered {(int)response.StatusCode} {response.ReasonPhrase}{(body.Length == 0 ? "" : $": {body[..Math.Min(body.Length, 2000)]}")}",
            response.StatusCode);
    }
}
