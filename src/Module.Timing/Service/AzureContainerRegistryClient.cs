using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core;

namespace VeloTime.Module.Timing.Service;

/// <summary>
/// Azure Resource Manager calls for registry tokens (Microsoft.ContainerRegistry tokens and generateCredentials,
/// api-version 2023-07-01). The Timing API's managed identity holds a custom role on the agent registry only, which
/// allows these calls and nothing else.
/// </summary>
public sealed class AzureContainerRegistryClient(HttpClient http, TokenCredential credential, AgentRegistrySettings settings,
    TimeProvider? timeProvider = null) : IAgentRegistryClient
{
    public const string ApiVersion = "2023-07-01";
    private static readonly string[] Scopes = ["https://management.azure.com/.default"];
    private static readonly Uri Management = new("https://management.azure.com");
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(60);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<AgentRegistryToken?> GetTokenAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, TokenPath(name), null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response, cancellationToken);
        return ToToken(await ReadAsync<TokenResource>(response, cancellationToken));
    }

    public async Task<AgentRegistryToken> PutTokenAsync(string name, string scopeMapId, CancellationToken cancellationToken)
    {
        var body = new TokenResource { Properties = new TokenProperties { ScopeMapId = scopeMapId, Status = "enabled" } };
        using (var response = await SendAsync(HttpMethod.Put, TokenPath(name), body, cancellationToken))
        {
            await EnsureSuccessAsync(response, cancellationToken);
        }

        // Creating a token is a long-running operation; its provisioningState says when it can take passwords.
        var deadline = _time.GetUtcNow() + PollTimeout;
        while (true)
        {
            var token = await GetResourceAsync(name, cancellationToken);
            var state = token?.Properties?.ProvisioningState;
            if (token is not null && string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase)) return ToToken(token);
            if (string.Equals(state, "Failed", StringComparison.OrdinalIgnoreCase) || string.Equals(state, "Canceled", StringComparison.OrdinalIgnoreCase))
                throw new HttpRequestException($"Creating registry token {name} ended as {state}.");
            if (_time.GetUtcNow() > deadline) throw new TimeoutException($"Registry token {name} was not provisioned in time.");
            await Task.Delay(PollInterval, _time, cancellationToken);
        }
    }

    public async Task<AgentRegistryTokenPassword> GeneratePasswordAsync(string tokenId, string passwordName, DateTime expiresAtUtc, CancellationToken cancellationToken)
    {
        var body = new GenerateCredentialsRequest { TokenId = tokenId, Name = passwordName, Expiry = DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc) };
        var response = await SendAsync(HttpMethod.Post, $"{settings.ResourceId}/generateCredentials", body, cancellationToken);
        try
        {
            // 202: the result is served at Location once the operation finishes.
            var deadline = _time.GetUtcNow() + PollTimeout;
            while (response.StatusCode == HttpStatusCode.Accepted)
            {
                var location = response.Headers.Location ?? throw new HttpRequestException("generateCredentials answered 202 without a Location header.");
                if (_time.GetUtcNow() > deadline) throw new TimeoutException("Generating the registry password did not finish in time.");
                var wait = response.Headers.RetryAfter?.Delta is { } delta && delta < TimeSpan.FromSeconds(10) ? delta : PollInterval;
                response.Dispose();
                await Task.Delay(wait, _time, cancellationToken);
                response = await SendAsync(HttpMethod.Get, location, null, cancellationToken);
            }

            await EnsureSuccessAsync(response, cancellationToken);
            var result = await ReadAsync<GenerateCredentialsResult>(response, cancellationToken);
            var password = result.Passwords?.FirstOrDefault(candidate => candidate.Name == passwordName)
                ?? throw new HttpRequestException($"generateCredentials returned no {passwordName}.");
            return new AgentRegistryTokenPassword(passwordName, Utc(password.CreationTime), Utc(password.Expiry), password.Value);
        }
        finally
        {
            response.Dispose();
        }
    }

    public async Task DeleteTokenAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, TokenPath(name), null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        await EnsureSuccessAsync(response, cancellationToken);
        // Deletion is asynchronous too; wait until the token is gone so a following issue starts from scratch.
        var deadline = _time.GetUtcNow() + PollTimeout;
        while (await GetResourceAsync(name, cancellationToken) is not null)
        {
            if (_time.GetUtcNow() > deadline) throw new TimeoutException($"Registry token {name} was not deleted in time.");
            await Task.Delay(PollInterval, _time, cancellationToken);
        }
    }

    private async Task<TokenResource?> GetResourceAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, TokenPath(name), null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response, cancellationToken);
        return await ReadAsync<TokenResource>(response, cancellationToken);
    }

    private string TokenPath(string name) => $"{settings.ResourceId}/tokens/{Uri.EscapeDataString(name)}";

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken) =>
        SendAsync(method, new Uri(Management, $"{path}?api-version={ApiVersion}"), body, cancellationToken);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri uri, object? body, CancellationToken cancellationToken)
    {
        // Operation URLs from Location must stay on Resource Manager: the bearer token goes with them.
        if (!string.Equals(uri.Host, Management.Host, StringComparison.OrdinalIgnoreCase) || uri.Scheme != Uri.UriSchemeHttps)
            throw new HttpRequestException($"Refusing to send the Azure token to {uri.Host}.");
        var token = await credential.GetTokenAsync(new TokenRequestContext(Scopes), cancellationToken);
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        return await http.SendAsync(request, cancellationToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        // ARM errors carry a code and message, never secrets; keep them for the log.
        var detail = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new HttpRequestException($"Azure Resource Manager answered {(int)response.StatusCode}: {Truncate(detail, 500)}", null, response.StatusCode);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken) ?? throw new JsonException($"Empty {typeof(T).Name} response.");

    private static AgentRegistryToken ToToken(TokenResource resource) => new(
        resource.Id ?? throw new JsonException("The token has no id."),
        resource.Name ?? string.Empty,
        resource.Properties?.ScopeMapId,
        string.Equals(resource.Properties?.Status, "enabled", StringComparison.OrdinalIgnoreCase),
        (resource.Properties?.Credentials?.Passwords ?? [])
            .Where(password => password.Name is not null)
            .Select(password => new AgentRegistryTokenPassword(password.Name!, Utc(password.CreationTime), Utc(password.Expiry)))
            .ToList());

    private static DateTime? Utc(DateTimeOffset? value) => value?.UtcDateTime;

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class TokenResource
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public TokenProperties? Properties { get; set; }
    }

    private sealed class TokenProperties
    {
        public string? ScopeMapId { get; set; }
        public string? Status { get; set; }
        public string? ProvisioningState { get; set; }
        public TokenCredentialsProperties? Credentials { get; set; }
    }

    private sealed class TokenCredentialsProperties
    {
        public List<TokenPassword>? Passwords { get; set; }
    }

    private sealed class TokenPassword
    {
        public string? Name { get; set; }
        public string? Value { get; set; }
        public DateTimeOffset? CreationTime { get; set; }
        public DateTimeOffset? Expiry { get; set; }
    }

    private sealed class GenerateCredentialsRequest
    {
        public string? TokenId { get; set; }
        public string? Name { get; set; }
        public DateTime? Expiry { get; set; }
    }

    private sealed class GenerateCredentialsResult
    {
        public string? Username { get; set; }
        public List<TokenPassword>? Passwords { get; set; }
    }
}
