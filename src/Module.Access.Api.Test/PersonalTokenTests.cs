using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.TestSupport;

namespace VeloTime.Module.Access.Api.Test;

/// <summary>Personal access tokens (api/access-contract.md "Personal access tokens").</summary>
[Collection(nameof(AccessApiCollection))]
public sealed class PersonalTokenTests(PostgresFixture database) : IAsyncLifetime
{
    private readonly Guid rider = Guid.NewGuid(), other = Guid.NewGuid();
    private AccessApiFactory factory = null!;

    public async Task InitializeAsync()
    {
        if (IntegrationEnvironment.IsMissing(PostgresFixture.ConfigurationKey)) return;
        await database.ResetAsync();
        factory = new AccessApiFactory(database);
    }

    public async Task DisposeAsync()
    {
        if (factory is not null) await factory.DisposeAsync();
    }

    private HttpClient TokenClient(string token)
    {
        var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<PersonalTokenCreatedDTO> CreateAsync(HttpClient client, string name = "Pacing app", DateTimeOffset? expiresAt = null)
    {
        var response = await client.PostAsJsonAsync(AccessRoutes.MyPersonalTokens, new CreatePersonalTokenRequest(name, expiresAt));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PersonalTokenCreatedDTO>())!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
    }

    [PostgresFact]
    public async Task Created_token_is_shown_once_and_signs_in_to_the_snapshot_and_its_identity()
    {
        var owner = factory.ClientFor(rider);
        var created = await CreateAsync(owner);
        Assert.StartsWith($"vt_pat_{created.Token.Id:N}_", created.Value);
        Assert.Equal([PersonalTokenScopes.LiveRead], created.Token.Scopes);
        Assert.True(PersonalTokenFormat.TryParse(created.Value, out var id, out _));
        Assert.Equal(created.Token.Id, id);

        var listed = Assert.Single((await owner.GetFromJsonAsync<List<PersonalTokenDTO>>(AccessRoutes.MyPersonalTokens))!);
        Assert.Equal(created.Token.Id, listed.Id);
        Assert.Null(listed.LastUsedAt);
        Assert.DoesNotContain(created.Value[^20..], await owner.GetStringAsync(AccessRoutes.MyPersonalTokens));

        var token = TokenClient(created.Value);
        var snapshot = (await token.GetFromJsonAsync<AccessSnapshotDTO>(AccessRoutes.MySnapshot))!;
        Assert.Equal(rider, snapshot.UserId);
        var identity = (await token.GetFromJsonAsync<PersonalTokenIdentityDTO>(AccessRoutes.MyPersonalToken))!;
        Assert.Equal((created.Token.Id, rider, (DateTimeOffset?)null), (identity.TokenId, identity.UserId, identity.ExpiresAt));
        Assert.Equal([PersonalTokenScopes.LiveRead], identity.Scopes);

        listed = Assert.Single((await owner.GetFromJsonAsync<List<PersonalTokenDTO>>(AccessRoutes.MyPersonalTokens))!);
        Assert.Equal(factory.Clock.Now, listed.LastUsedAt);
    }

    [PostgresFact]
    public async Task Token_that_cannot_be_checked_is_unavailable_not_invalid()
    {
        await using var down = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IPersonalTokenResolver, UnavailableTokenResolver>()));
        using var client = down.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", PersonalTokenFormat.Format(Guid.NewGuid(), "secret"));
        foreach (var path in new[] { AccessRoutes.MySnapshot, AccessRoutes.MyPersonalToken })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(PersonalTokenAuthentication.UnavailableRetryAfter, response.Headers.RetryAfter?.Delta);
            Assert.Empty(response.Headers.WwwAuthenticate);
        }
    }

    /// <summary>Access cannot be asked about any token.</summary>
    private sealed class UnavailableTokenResolver : IPersonalTokenResolver
    {
        public Task<PersonalTokenIdentityDTO?> ResolveAsync(string token, CancellationToken cancellationToken) =>
            throw new PersonalTokenUnavailableException("Access unreachable.");
    }

    [PostgresFact]
    public async Task Mcp_token_carries_its_scope_and_reads_the_snapshot()
    {
        // docs/mcp-server-plan.md phase 1: the MCP server's tokens; Statistics reads the snapshot with them for coach checks.
        var owner = factory.ClientFor(rider);
        var response = await owner.PostAsJsonAsync(AccessRoutes.MyPersonalTokens,
            new CreatePersonalTokenRequest("Claude", Scopes: [PersonalTokenScopes.McpRead, PersonalTokenScopes.LiveRead]));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<PersonalTokenCreatedDTO>())!;
        Assert.Equal([PersonalTokenScopes.LiveRead, PersonalTokenScopes.McpRead], created.Token.Scopes);

        var mcpOnly = await owner.PostAsJsonAsync(AccessRoutes.MyPersonalTokens,
            new CreatePersonalTokenRequest("Assistant", Scopes: [PersonalTokenScopes.McpRead]));
        var token = TokenClient((await mcpOnly.Content.ReadFromJsonAsync<PersonalTokenCreatedDTO>())!.Value);
        Assert.Equal(rider, (await token.GetFromJsonAsync<AccessSnapshotDTO>(AccessRoutes.MySnapshot))!.UserId);
        Assert.Equal([PersonalTokenScopes.McpRead], (await token.GetFromJsonAsync<PersonalTokenIdentityDTO>(AccessRoutes.MyPersonalToken))!.Scopes);
        Assert.Equal(HttpStatusCode.Forbidden, (await token.GetAsync(AccessRoutes.MyPersonalTokens)).StatusCode);
    }

    [PostgresFact]
    public async Task Tokens_cannot_reach_other_access_endpoints()
    {
        var created = await CreateAsync(factory.ClientFor(rider));
        var token = TokenClient(created.Value);
        Assert.Equal(HttpStatusCode.Forbidden, (await token.GetAsync(AccessRoutes.MyPersonalTokens)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await token.PostAsJsonAsync(AccessRoutes.MyPersonalTokens, new CreatePersonalTokenRequest("More"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await token.GetAsync($"{AccessRoutes.Grants}?mine=true")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await token.GetAsync($"{AccessRoutes.Audit}?objectType={AccessObjectTypes.Rider}&objectId={rider}")).StatusCode);
        // A Keycloak token has no personal token identity.
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(rider).GetAsync(AccessRoutes.MyPersonalToken)).StatusCode);
    }

    [PostgresFact]
    public async Task Wrong_malformed_revoked_and_expired_tokens_are_rejected()
    {
        var owner = factory.ClientFor(rider);
        var created = await CreateAsync(owner);
        var wrongSecret = created.Value[..^4] + (created.Value.EndsWith("AAAA") ? "BBBB" : "AAAA");
        foreach (var value in new[] { wrongSecret, "vt_pat_nothing", $"vt_pat_{Guid.NewGuid():N}_secret" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await TokenClient(value).GetAsync(AccessRoutes.MySnapshot)).StatusCode);

        await AssertProblemAsync(await factory.ClientFor(other).DeleteAsync($"{AccessRoutes.MyPersonalTokens}/{created.Token.Id}"),
            HttpStatusCode.NotFound, AccessProblemCodes.TokenNotFound);
        Assert.Equal(HttpStatusCode.OK, (await TokenClient(created.Value).GetAsync(AccessRoutes.MySnapshot)).StatusCode);
        var revoked = (await (await owner.DeleteAsync($"{AccessRoutes.MyPersonalTokens}/{created.Token.Id}"))
            .Content.ReadFromJsonAsync<PersonalTokenDTO>())!;
        Assert.Equal(factory.Clock.Now, revoked.RevokedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenClient(created.Value).GetAsync(AccessRoutes.MySnapshot)).StatusCode);

        var expiring = await CreateAsync(owner, "Short", factory.Clock.Now.AddDays(1));
        Assert.Equal(HttpStatusCode.OK, (await TokenClient(expiring.Value).GetAsync(AccessRoutes.MySnapshot)).StatusCode);
        factory.Clock.Now = factory.Clock.Now.AddDays(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenClient(expiring.Value).GetAsync(AccessRoutes.MySnapshot)).StatusCode);
    }

    [PostgresFact]
    public async Task Creation_validates_name_end_scopes_and_the_live_token_limit()
    {
        var owner = factory.ClientFor(rider);
        foreach (var request in new[]
                 {
                     new CreatePersonalTokenRequest(" "),
                     new CreatePersonalTokenRequest(new string('x', PersonalTokenLimits.NameMaxLength + 1)),
                     new CreatePersonalTokenRequest("Past", factory.Clock.Now.AddMinutes(-1)),
                     new CreatePersonalTokenRequest("Admin", null, ["access:manage"]),
                 })
            await AssertProblemAsync(await owner.PostAsJsonAsync(AccessRoutes.MyPersonalTokens, request), HttpStatusCode.BadRequest,
                AccessProblemCodes.ScopeMismatch);

        var tokens = new List<PersonalTokenCreatedDTO>();
        for (var i = 0; i < PersonalTokenLimits.MaxActivePerUser; i++) tokens.Add(await CreateAsync(owner, $"Token {i}"));
        await AssertProblemAsync(await owner.PostAsJsonAsync(AccessRoutes.MyPersonalTokens, new CreatePersonalTokenRequest("One more")),
            HttpStatusCode.Conflict, AccessProblemCodes.TokenLimit);
        // Another account has its own limit; a revoked token frees a place.
        await CreateAsync(factory.ClientFor(other));
        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync($"{AccessRoutes.MyPersonalTokens}/{tokens[0].Token.Id}")).StatusCode);
        await CreateAsync(owner, "One more");
    }

    [PostgresFact]
    public async Task Rider_audit_records_token_creation_use_and_revocation()
    {
        var owner = factory.ClientFor(rider);
        var start = factory.Clock.Now;
        var created = await CreateAsync(owner, "Watch");
        factory.Clock.Now = start.AddMinutes(5);
        await TokenClient(created.Value).GetAsync(AccessRoutes.MySnapshot);
        factory.Clock.Now = start.AddMinutes(5).AddSeconds(30);
        // Uses within a minute of the last recorded one do not move it.
        await TokenClient(created.Value).GetAsync(AccessRoutes.MySnapshot);
        factory.Clock.Now = start.AddMinutes(10);
        await owner.DeleteAsync($"{AccessRoutes.MyPersonalTokens}/{created.Token.Id}");

        var audit = (await owner.GetFromJsonAsync<List<AccessAuditEventDTO>>(
            $"{AccessRoutes.Audit}?objectType={AccessObjectTypes.Rider}&objectId={rider}"))!;
        Assert.Equal([AccessAuditKinds.TokenRevoked, AccessAuditKinds.TokenUsed, AccessAuditKinds.TokenCreated], audit.Select(e => e.Kind));
        Assert.Equal([start.AddMinutes(10), start.AddMinutes(5), start], audit.Select(e => e.At));
        Assert.All(audit, e =>
        {
            Assert.Equal(created.Token.Id, e.TokenId);
            Assert.Equal("Watch", e.TokenName);
            Assert.Equal(rider, e.ActorId);
            Assert.Equal(PersonalTokenScopes.LiveRead, e.Role);
        });
        // Others' audits never show the rider's tokens.
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(other).GetAsync(
            $"{AccessRoutes.Audit}?objectType={AccessObjectTypes.Rider}&objectId={rider}")).StatusCode);
    }
}
