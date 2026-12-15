using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>A Timing API with an agent registry behind a fake Resource Manager (docs/agent-registry-access-plan.md).</summary>
public sealed class RegistryTimingApiFactory : TimingApiFactory
{
    public const string ResourceId = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/velotime-infra-test/providers/Microsoft.ContainerRegistry/registries/velotimetestagents";
    public FakeRegistry Registry { get; } = new();

    public static AgentRegistrySettings Settings { get; } = new(ResourceId, "velotimetestagents.azurecr.io", AgentRegistrySettings.DefaultScopeMap,
        TimeSpan.FromDays(365), ["agents/velotime-agent-x2:latest"], "agent-test-");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Settings);
            services.AddSingleton<IAgentRegistryClient>(Registry);
        });
    }

    /// <summary>An in-memory stand-in for the registry's tokens.</summary>
    public sealed class FakeRegistry : IAgentRegistryClient
    {
        private readonly Dictionary<string, (string ScopeMapId, bool Enabled, Dictionary<string, AgentRegistryTokenPassword> Passwords)> _tokens = [];
        private int _generated;
        public bool Unavailable { get; set; }
        public IReadOnlyCollection<string> TokenNames { get { lock (_tokens) return _tokens.Keys.ToList(); } }

        public void Clear()
        {
            lock (_tokens) _tokens.Clear();
            Unavailable = false;
        }

        /// <summary>Simulates a token edited by hand in the portal.</summary>
        public void Set(string name, string scopeMapId, bool enabled)
        {
            lock (_tokens) _tokens[name] = (scopeMapId, enabled, []);
        }

        public Task<AgentRegistryToken?> GetTokenAsync(string name, CancellationToken cancellationToken)
        {
            Check();
            lock (_tokens) return Task.FromResult(_tokens.TryGetValue(name, out var token) ? ToToken(name, token) : null);
        }

        public Task<AgentRegistryToken> PutTokenAsync(string name, string scopeMapId, CancellationToken cancellationToken)
        {
            Check();
            lock (_tokens)
            {
                var passwords = _tokens.TryGetValue(name, out var existing) ? existing.Passwords : [];
                _tokens[name] = (scopeMapId, true, passwords);
                return Task.FromResult(ToToken(name, _tokens[name]));
            }
        }

        public Task<AgentRegistryTokenPassword> GeneratePasswordAsync(string tokenId, string passwordName, DateTime expiresAtUtc, CancellationToken cancellationToken)
        {
            Check();
            lock (_tokens)
            {
                var name = tokenId[(tokenId.LastIndexOf('/') + 1)..];
                var password = new AgentRegistryTokenPassword(passwordName, DateTime.UtcNow, expiresAtUtc, $"secret-{++_generated}");
                _tokens[name].Passwords[passwordName] = password;
                return Task.FromResult(password);
            }
        }

        public Task DeleteTokenAsync(string name, CancellationToken cancellationToken)
        {
            Check();
            lock (_tokens) _tokens.Remove(name);
            return Task.CompletedTask;
        }

        private void Check()
        {
            if (Unavailable) throw new HttpRequestException("Resource Manager is down.");
        }

        private static AgentRegistryToken ToToken(string name, (string ScopeMapId, bool Enabled, Dictionary<string, AgentRegistryTokenPassword> Passwords) token) =>
            new($"{ResourceId}/tokens/{name}", name, token.ScopeMapId, token.Enabled,
                token.Passwords.Values.Select(password => password with { Value = null }).ToList());
    }
}

public sealed class AgentRegistryAccessEndpointTests(RegistryTimingApiFactory factory) : IClassFixture<RegistryTimingApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync()
    {
        factory.Registry.Clear();
        return factory.InitializeDatabaseAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task IssuesPullOnlyLoginsAndRotatesTheOlderPassword()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "registry-agent");
        var path = $"/api/timing/admin/installations/{installation.Id}/registry-access";
        var username = $"agent-test-{installation.Id:N}";

        var before = await admin.GetFromJsonAsync<AgentRegistryAccessDTO>(path);
        Assert.True(before!.Configured);
        Assert.False(before.Issued);
        Assert.Equal(username, before.Username);
        Assert.Equal(["velotimetestagents.azurecr.io/agents/velotime-agent-x2:latest"], before.Images);

        factory.Clock.UtcNow = new DateTimeOffset(2026, 12, 15, 12, 0, 0, 500, TimeSpan.Zero);
        var first = await IssueAsync(admin, path);
        Assert.Equal(username, first.Username);
        Assert.Equal("velotimetestagents.azurecr.io", first.LoginServer);
        Assert.Equal("password1", first.PasswordName);
        Assert.Equal(new DateTime(2027, 12, 15, 12, 0, 0, DateTimeKind.Utc), first.ExpiresAtUtc);
        Assert.False(string.IsNullOrEmpty(first.Password));

        factory.Clock.UtcNow = factory.Clock.UtcNow.AddDays(30);
        var second = await IssueAsync(admin, path);
        Assert.Equal("password2", second.PasswordName);
        Assert.NotEqual(first.Password, second.Password);

        // Both slots taken: the password that expires first is replaced, the newer one keeps working.
        factory.Clock.UtcNow = factory.Clock.UtcNow.AddDays(30);
        Assert.Equal("password1", (await IssueAsync(admin, path)).PasswordName);

        var after = await admin.GetFromJsonAsync<AgentRegistryAccessDTO>(path);
        Assert.True(after!.Issued);
        Assert.Equal(["password1", "password2"], after.Passwords.Select(password => password.Name));
        Assert.Equal(username, Assert.Single(factory.Registry.TokenNames));
        // The listing never carries a password value.
        Assert.DoesNotContain("secret-", await admin.GetStringAsync(path));
    }

    [Fact]
    public async Task RevokeDeletesTheLoginAndIssuingPutsTheTokenBackOnThePullOnlyScopeMap()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "revoked-registry-agent");
        var path = $"/api/timing/admin/installations/{installation.Id}/registry-access";
        await IssueAsync(admin, path);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(path)).StatusCode);
        Assert.Empty(factory.Registry.TokenNames);
        Assert.False((await admin.GetFromJsonAsync<AgentRegistryAccessDTO>(path))!.Issued);

        // A token moved to a push scope map by hand goes back to the pull-only one when a password is issued.
        var username = $"agent-test-{installation.Id:N}";
        factory.Registry.Set(username, $"{RegistryTimingApiFactory.ResourceId}/scopeMaps/_repositories_push", enabled: true);
        await IssueAsync(admin, path);
        var token = await factory.Registry.GetTokenAsync(username, CancellationToken.None);
        Assert.Equal(RegistryTimingApiFactory.Settings.ScopeMapId, token!.ScopeMapId);
    }

    [Fact]
    public async Task DeletingTheInstallationDeletesItsLogin()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "deleted-registry-agent");
        await IssueAsync(admin, $"/api/timing/admin/installations/{installation.Id}/registry-access");

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/timing/admin/installations/{installation.Id}")).StatusCode);
        Assert.Empty(factory.Registry.TokenNames);
    }

    [Fact]
    public async Task DeletingTheInstallationThroughTheInstallationsRouteAlsoDeletesItsLogin()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "deleted-route-registry-agent");
        await IssueAsync(admin, $"/api/timing/admin/installations/{installation.Id}/registry-access");

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/timing/installations/{installation.Id}")).StatusCode);
        Assert.Empty(factory.Registry.TokenNames);
    }

    [Fact]
    public async Task UnknownInstallationsAre404AndAnUnreachableRegistryIs503()
    {
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/timing/admin/installations/{Guid.NewGuid()}/registry-access")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/timing/admin/installations/{Guid.NewGuid()}/registry-access/password", null)).StatusCode);

        var installation = await CreateInstallationAsync(admin, "unreachable-registry-agent");
        factory.Registry.Unavailable = true;
        var response = await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/registry-access/password", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        // A failed registry call does not block deleting the installation.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/timing/admin/installations/{installation.Id}")).StatusCode);
    }

    private static async Task<AgentRegistryPasswordDTO> IssueAsync(HttpClient admin, string path)
    {
        var response = await admin.PostAsync(path + "/password", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AgentRegistryPasswordDTO>())!;
    }

    internal static async Task<InstallationDTO> CreateInstallationAsync(HttpClient admin, string agentId)
    {
        var created = await admin.PostAsJsonAsync("/api/timing/admin/installations",
            new SaveInstallationRequest(null, agentId, "MyLaps_X2", "Registry access test"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<InstallationDTO>())!;
    }
}

/// <summary>The default Timing API has no registry configured: the page shows that, and issuing answers 503.</summary>
public sealed class AgentRegistryNotConfiguredTests(TimingApiFactory factory) : IClassFixture<TimingApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ReportsNotConfiguredAndRefusesToIssue()
    {
        using var admin = factory.CreateClient();
        var installation = await AgentRegistryAccessEndpointTests.CreateInstallationAsync(admin, "no-registry-agent");
        var path = $"/api/timing/admin/installations/{installation.Id}/registry-access";

        var access = await admin.GetFromJsonAsync<AgentRegistryAccessDTO>(path);
        Assert.False(access!.Configured);
        Assert.Null(access.Username);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await admin.PostAsync(path + "/password", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/timing/admin/installations/{installation.Id}")).StatusCode);
    }
}
