using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.TestSupport;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>Agent enrollment and token service (docs/agent-onboarding-plan.md, phase 2).</summary>
public sealed class AgentEnrollmentEndpointTests(TimingApiFactory factory) : IClassFixture<TimingApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Enrollment_TradesACodeOnceForASecretThatFetchesScopedTokens()
    {
        using var admin = factory.CreateClient();
        using var agent = AgentClient("10.0.0.1");
        var installation = await CreateInstallationAsync(admin, "enroll-agent");
        var code = await IssueCodeAsync(admin, installation.Id);

        // As an operator might type it: lower case, spaces instead of dashes.
        var enrolled = await agent.PostAsJsonAsync("/api/timing/agents/enroll",
            new AgentEnrollRequest { EnrollmentCode = code.Code.ToLowerInvariant().Replace('-', ' ') });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var enrollment = (await enrolled.Content.ReadFromJsonAsync<AgentEnrollmentDTO>())!;
        Assert.Equal("enroll-agent", enrollment.AgentId);
        Assert.StartsWith("vta_", enrollment.AgentSecret);
        Assert.Equal(TimingApiFactory.AgentTokenNamespace, enrollment.FullyQualifiedNamespace);
        Assert.Equal(("velotime-agent", "velotime-agent-control", "enroll-agent"),
            (enrollment.AgentTopic, enrollment.ControlTopic, enrollment.ControlSubscription));

        // A code works once.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await agent.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = code.Code })).StatusCode);
        var listed = await GetInstallationAsync(admin, installation.Id);
        Assert.Equal("Active", listed.AgentStatus);
        Assert.Null(listed.EnrollmentCodeExpiresAtUtc);
        Assert.Null(listed.AgentTokenFetchedAtUtc);

        var tokens = await FetchTokensAsync(agent, enrollment.AgentSecret);
        Assert.Equal("enroll-agent", tokens.AgentId);
        var now = factory.Clock.GetUtcNow();
        Assert.InRange(tokens.Send.ExpiresAtUtc - now.UtcDateTime, TimeSpan.FromMinutes(59), TimeSpan.FromMinutes(60));
        AssertToken(tokens.Send, $"https://{TimingApiFactory.AgentTokenNamespace}/velotime-agent", "agent-token-send", TimingApiFactory.AgentTokenSendKey);
        AssertToken(tokens.Listen, $"https://{TimingApiFactory.AgentTokenNamespace}/velotime-agent-control/subscriptions/enroll-agent",
            "agent-token-listen", TimingApiFactory.AgentTokenListenKey);
        Assert.Equal(now.UtcDateTime, (await GetInstallationAsync(admin, installation.Id)).AgentTokenFetchedAtUtc!.Value, TimeSpan.FromMilliseconds(1));

        // Re-enrolling with a new code replaces the secret: the old copy stops working.
        var again = await EnrollAsync(agent, (await IssueCodeAsync(admin, installation.Id)).Code);
        Assert.NotEqual(enrollment.AgentSecret, again.AgentSecret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(agent, enrollment.AgentSecret)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TokenAsync(agent, again.AgentSecret)).StatusCode);

        // Revoking stops token issuing.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/revoke", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(agent, again.AgentSecret)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(agent, "vta_not-a-secret")).StatusCode);
        using var anonymous = new HttpRequestMessage(HttpMethod.Post, "/api/timing/agents/token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.SendAsync(anonymous)).StatusCode);
    }

    [Fact]
    public async Task Enrollment_RefusesExpiredCodesAndRevokedAgents()
    {
        using var admin = factory.CreateClient();
        using var agent = AgentClient("10.0.0.2");
        var installation = await CreateInstallationAsync(admin, "expiring-agent");
        var code = await IssueCodeAsync(admin, installation.Id);
        var start = factory.Clock.UtcNow;
        try
        {
            factory.Clock.UtcNow = start.AddHours(48).AddSeconds(1);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await agent.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = code.Code })).StatusCode);
        }
        finally { factory.Clock.UtcNow = start; }
        Assert.Equal("Pending", (await GetInstallationAsync(admin, installation.Id)).AgentStatus);

        var fresh = await IssueCodeAsync(admin, installation.Id);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/revoke", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await agent.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = fresh.Code })).StatusCode);
        Assert.Equal("Revoked", (await GetInstallationAsync(admin, installation.Id)).AgentStatus);
    }

    [Fact]
    public async Task Enrollment_UsesACodeOnceUnderConcurrency()
    {
        // SQLite shares one in-memory connection between requests, so concurrency is only meaningful on PostgreSQL.
        if (IntegrationEnvironment.IsMissing("VELOTIME_TEST_POSTGRES")) return;
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "racing-agent");
        var code = await IssueCodeAsync(admin, installation.Id);
        var clients = Enumerable.Range(0, 6).Select(i => AgentClient($"198.51.100.{i + 1}")).ToList();
        try
        {
            var responses = await Task.WhenAll(clients.Select(client =>
                client.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = code.Code })));
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        }
        finally { clients.ForEach(client => client.Dispose()); }
    }

    [Fact]
    public async Task Enrollment_IsRateLimitedPerClientAddress()
    {
        using var flooding = AgentClient("192.0.2.10");
        using var other = AgentClient("192.0.2.11");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
            statuses.Add((await flooding.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = "VT-AAAAA-AAAAA-AAAAA-AAAAA" })).StatusCode);
        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await other.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = "VT-AAAAA-AAAAA-AAAAA-AAAAA" })).StatusCode);
    }

    [Fact]
    public async Task WithoutAnEnrollmentAddressCodesAreBareAndInClusterCodesAreRefused()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "bare-code-agent");

        var code = await IssueCodeAsync(admin, installation.Id);
        Assert.Matches("^VT-[A-Z2-7]{5}(-[A-Z2-7]{5}){3}$", code.Code);
        Assert.Null(code.ApiUrl);
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/enrollment-code?inCluster=true", null)).StatusCode);
    }

    /// <summary>An unauthenticated client behind the gateway, which appends the client address to X-Forwarded-For.</summary>
    private HttpClient AgentClient(string address)
    {
        var client = factory.CreateClient();
        // The first entry is the client's own claim and must not pick the rate limit partition.
        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"203.0.113.99, {address}");
        return client;
    }

    private static async Task<InstallationDTO> CreateInstallationAsync(HttpClient admin, string agentId)
    {
        var created = await admin.PostAsJsonAsync("/api/timing/admin/installations",
            new SaveInstallationRequest(null, agentId, "MyLaps_X2", "Enrollment test"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<InstallationDTO>())!;
    }

    private static async Task<EnrollmentCodeDTO> IssueCodeAsync(HttpClient admin, Guid installationId) =>
        (await (await admin.PostAsync($"/api/timing/admin/installations/{installationId}/enrollment-code", null))
            .Content.ReadFromJsonAsync<EnrollmentCodeDTO>())!;

    private static async Task<InstallationDTO> GetInstallationAsync(HttpClient admin, Guid installationId) =>
        Assert.Single((await admin.GetFromJsonAsync<List<InstallationDTO>>("/api/timing/admin/installations"))!, i => i.Id == installationId);

    private static async Task<AgentEnrollmentDTO> EnrollAsync(HttpClient agent, string code)
    {
        var response = await agent.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = code });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AgentEnrollmentDTO>())!;
    }

    private static async Task<HttpResponseMessage> TokenAsync(HttpClient agent, string secret)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/timing/agents/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return await agent.SendAsync(request);
    }

    private static async Task<AgentTokensDTO> FetchTokensAsync(HttpClient agent, string secret)
    {
        var response = await TokenAsync(agent, secret);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AgentTokensDTO>())!;
    }

    /// <summary>Checks a token against the documented SAS format, recomputing the signature with the rule's key.</summary>
    private static void AssertToken(AgentSasTokenDTO token, string resourceUri, string keyName, string key)
    {
        const string prefix = "SharedAccessSignature ";
        Assert.StartsWith(prefix, token.Token);
        var fields = token.Token[prefix.Length..].Split('&').Select(field => field.Split('=', 2)).ToDictionary(f => f[0], f => f[1]);
        Assert.Equal(resourceUri, WebUtility.UrlDecode(fields["sr"]));
        Assert.Equal(keyName, fields["skn"]);
        var expiry = long.Parse(fields["se"]);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(expiry).UtcDateTime, token.ExpiresAtUtc);
        var expected = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),
            Encoding.UTF8.GetBytes(fields["sr"] + "\n" + fields["se"])));
        Assert.Equal(expected, WebUtility.UrlDecode(fields["sig"]));
    }
}
