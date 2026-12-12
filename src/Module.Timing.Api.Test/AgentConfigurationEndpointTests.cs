using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Agent.Interface;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>Remote agent configuration, phase 1 (docs/agent-remote-configuration-plan.md).</summary>
public sealed class AgentConfigurationEndpointTests(TimingApiFactory factory) : IClassFixture<TimingApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly JsonElement LegacySchema = JsonSerializer.SerializeToElement(new Dictionary<string, object>
    {
        ["type"] = "object",
        ["properties"] = new Dictionary<string, object>
        {
            ["connectionString"] = new Dictionary<string, object>
            {
                ["type"] = "string", ["title"] = "v1 database", [AgentConfiguration.Keywords.Secret] = true,
                [AgentConfiguration.Keywords.Restart] = true, ["minLength"] = 10
            },
            ["trackSlug"] = new Dictionary<string, object> { ["type"] = "string", ["pattern"] = "^[a-z0-9-]+$", ["default"] = "sola-arena" },
            ["cutoverUtc"] = new Dictionary<string, object> { ["type"] = new[] { "string", "null" }, ["format"] = "date-time" },
            ["pageSize"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 100, ["maximum"] = 10000 },
            ["startupRetry"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "time-span" },
            ["mode"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "Fast", "Slow" } }
        },
        ["required"] = new[] { "connectionString", "trackSlug" }
    });

    private static readonly JsonElement AgentSchema = JsonSerializer.SerializeToElement(new Dictionary<string, object>
    {
        ["type"] = "object",
        ["properties"] = new Dictionary<string, object>
        {
            ["replay"] = new Dictionary<string, object>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object>
                {
                    ["chunkSize"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1 },
                    ["agentStoreEnabled"] = new Dictionary<string, object> { ["type"] = "boolean" }
                }
            },
            ["logLevels"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = new Dictionary<string, object> { ["type"] = "string" } }
        }
    });

    [Fact]
    public async Task Configuration_RoundTripsFromAdminToAgentWithEncryptedSecrets()
    {
        using var admin = factory.CreateClient();
        using var agent = AgentClient("10.1.0.1");
        var (installation, secret) = await EnrolledAgentAsync(admin, agent, "config-agent");

        // Before any save: version 0, no sections, and Admin has no schema to edit against.
        var empty = await GetConfigurationAsync(agent, secret);
        Assert.Equal(0, empty.Version);
        Assert.Empty(empty.Sections);
        Assert.Null((await GetAdminAsync(admin, installation.Id)).Schema);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveAsync(admin, installation.Id, Request(0, LegacyValues(), Secret("legacy.connectionString", "Host=v1;Password=pw")))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await ReportSchemaAsync(agent, secret, Report())).StatusCode);
        var opened = await GetAdminAsync(admin, installation.Id);
        Assert.NotNull(opened.Schema);
        Assert.True(opened.Schema!.ReportedByThisAgent);
        Assert.Equal(["agent", "legacy"], opened.Schema.Sections.Keys.Order());
        Assert.True(opened.SecretStorageConfigured);
        Assert.False(opened.AgentNotifiedOnSave);

        var saved = await SaveAsync(admin, installation.Id,
            Request(0, LegacyValues(), Secret("legacy.connectionString", "Host=v1;Password=pw"), "First"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var version = (await saved.Content.ReadFromJsonAsync<AgentConfigurationVersionDTO>())!;
        Assert.Equal(1, version.Version);
        Assert.Equal(["legacy.connectionString"], version.SecretKeys);
        Assert.Equal(["legacy.connectionString"], version.ChangedSecretKeys);
        // An agent on protocol 1 is not told; it polls.
        Assert.Empty(factory.Messages.ConfigurationChanges);

        // Admin never sees the secret value; the database holds it encrypted.
        var adminView = await (await admin.GetAsync($"/api/timing/admin/installations/{installation.Id}/configuration")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Password=pw", adminView);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<TimingDbContext>().Set<AgentConfigurationSecret>()
                .SingleAsync(s => s.InstallationId == installation.Id);
            Assert.StartsWith("v1:", stored.Ciphertext);
            Assert.DoesNotContain("Password", stored.Ciphertext);
        }

        // The agent gets the values with the secret in clear, and an ETag that answers 304 while nothing changed.
        using var fetch = Authorized(HttpMethod.Get, "/api/timing/agents/configuration", secret);
        var fetched = await agent.SendAsync(fetch);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal("\"1\"", fetched.Headers.ETag!.Tag);
        var configuration = (await fetched.Content.ReadFromJsonAsync<AgentConfigurationV1>())!;
        Assert.Equal(1, configuration.Version);
        Assert.Equal("Host=v1;Password=pw", configuration.Sections["legacy"].GetProperty("connectionString").GetString());
        Assert.Equal("sola-arena", configuration.Sections["legacy"].GetProperty("trackSlug").GetString());
        Assert.Equal(7, configuration.Sections["agent"].GetProperty("replay").GetProperty("chunkSize").GetInt32());
        using var conditional = Authorized(HttpMethod.Get, "/api/timing/agents/configuration", secret);
        conditional.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"1\""));
        Assert.Equal(HttpStatusCode.NotModified, (await agent.SendAsync(conditional)).StatusCode);

        // From protocol 2 a save sends the hint; a save that leaves the secret alone keeps it.
        await SetProtocolAsync(installation.Id, AgentConfiguration.MinimumProtocolVersion);
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, installation.Id, Request(1, LegacyValues(pageSize: 2000)))).StatusCode);
        var hint = Assert.Single(factory.Messages.ConfigurationChanges);
        Assert.Equal(("config-agent", 2), (hint.AgentId, hint.Version));
        var second = await GetConfigurationAsync(agent, secret);
        Assert.Equal(2, second.Version);
        Assert.Equal("Host=v1;Password=pw", second.Sections["legacy"].GetProperty("connectionString").GetString());
        Assert.Equal(2000, second.Sections["legacy"].GetProperty("pageSize").GetInt32());

        // A stale edit is a conflict.
        Assert.Equal(HttpStatusCode.Conflict, (await SaveAsync(admin, installation.Id, Request(1, LegacyValues()))).StatusCode);

        // The agent reports back, and Admin shows it with the history.
        Assert.Equal(HttpStatusCode.NoContent, (await ReportStatusAsync(agent, secret, new AgentConfigurationStatusV1
        {
            Version = 2, State = AgentConfiguration.States.Rejected, Errors = ["legacy.pageSize: too large for this server"],
            LocalOverrides = ["legacy.trackSlug"]
        })).StatusCode);
        var withStatus = await GetAdminAsync(admin, installation.Id);
        Assert.Equal((2, "Rejected"), (withStatus.Status!.Version, withStatus.Status.State));
        Assert.Equal(["legacy.trackSlug"], withStatus.Status.LocalOverrides);
        Assert.Equal(2, withStatus.Current!.Version);
        Assert.Empty(withStatus.Problems);
        var versions = (await admin.GetFromJsonAsync<List<AgentConfigurationVersionDTO>>(
            $"/api/timing/admin/installations/{installation.Id}/configuration/versions"))!;
        Assert.Equal([2, 1], versions.Select(v => v.Version));
        Assert.Empty(versions[0].ChangedSecretKeys);
        Assert.Equal("First", versions[1].Comment);

        // Clearing a required secret fails; revoking the agent stops delivery.
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await SaveAsync(admin, installation.Id, Request(2, LegacyValues(), clear: ["legacy.connectionString"]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/revoke", null)).StatusCode);
        using var revoked = Authorized(HttpMethod.Get, "/api/timing/agents/configuration", secret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.SendAsync(revoked)).StatusCode);
    }

    [Fact]
    public async Task Save_RefusesValuesOutsideTheSchema()
    {
        using var admin = factory.CreateClient();
        using var agent = AgentClient("10.1.0.2");
        var (installation, secret) = await EnrolledAgentAsync(admin, agent, "invalid-config-agent");
        Assert.Equal(HttpStatusCode.NoContent, (await ReportSchemaAsync(agent, secret, Report())).StatusCode);

        var values = new Dictionary<string, JsonElement>
        {
            ["legacy"] = JsonSerializer.SerializeToElement(new
            {
                trackSlug = "Sola Arena",
                cutoverUtc = "2026-07-01T12:00:00+02:00",
                pageSize = 50,
                startupRetry = "PT30S",
                mode = "Medium",
                unknown = 1,
                connectionString = "inline secret"
            }),
            ["agent"] = JsonSerializer.SerializeToElement(new { replay = new { chunkSize = "many" }, logLevels = new[] { 1 } }),
            ["x2"] = JsonSerializer.SerializeToElement(new { host = "decoder" })
        };
        var response = await SaveAsync(admin, installation.Id, Request(0, values, Secret("legacy.trackSlug", "not secret")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        foreach (var expected in new[] { "x2: unknown section", "legacy.connectionString: secret settings", "legacy.trackSlug: not a secret setting" })
            Assert.Contains(expected, body);

        // The same values without the request-shape mistakes fail on the schema itself.
        values["legacy"] = JsonSerializer.SerializeToElement(new
        {
            trackSlug = "Sola Arena", cutoverUtc = "2026-07-01T12:00:00+02:00", pageSize = 50, startupRetry = "PT30S", mode = "Medium", unknown = 1
        });
        values.Remove("x2");
        body = await (await SaveAsync(admin, installation.Id, Request(0, values))).Content.ReadAsStringAsync();
        foreach (var expected in new[]
                 {
                     "legacy.trackSlug: does not match", "legacy.cutoverUtc: not a valid date-time", "legacy.pageSize: at least 100",
                     "legacy.startupRetry: not a valid time-span", "legacy.mode: must be one of", "legacy.unknown: unknown setting",
                     "legacy.connectionString: a value is required", "agent.replay.chunkSize: must be a whole number", "agent.logLevels[0]: must be text"
                 })
            Assert.Contains(expected, body);
    }

    [Fact]
    public async Task SchemaReport_RefusesShapesOutsideTheSubsetAndIsSharedByAgentType()
    {
        using var admin = factory.CreateClient();
        using var agent = AgentClient("10.1.0.3");
        var (_, secret) = await EnrolledAgentAsync(admin, agent, "schema-agent");
        var unsupported = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object>
            {
                ["choice"] = new Dictionary<string, object> { ["type"] = "string", ["oneOf"] = new object[] { new { type = "string" } } },
                ["untyped"] = new Dictionary<string, object> { ["title"] = "No type" },
                ["port"] = new Dictionary<string, object> { ["type"] = "integer", [AgentConfiguration.Keywords.Secret] = true },
                ["group"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object> { ["inner"] = new { type = "object", properties = new { } } }
                }
            }
        });
        var response = await ReportSchemaAsync(agent, secret, new AgentConfigurationSchemaReportV1
        {
            AgentType = "X2", AgentVersion = "2.9.0", Sections = new() { ["x2"] = unsupported, ["Bad Name"] = LegacySchema }
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        foreach (var expected in new[] { "x2.untyped: type is missing", "x2.choice: keyword oneOf", "x2.port: only string settings can be secret",
                     "x2.group.inner: groups cannot be nested", "Bad Name: section names" })
            Assert.Contains(expected, body);

        // A second agent of the type, never started, borrows the first one's schema.
        Assert.Equal(HttpStatusCode.NoContent, (await ReportSchemaAsync(agent, secret, Report("X2"))).StatusCode);
        var other = await CreateInstallationAsync(admin, "schema-agent-2", agentType: "X2");
        Assert.Equal("X2", other.AgentType);
        Assert.Contains("X2", (await admin.GetFromJsonAsync<List<string>>("/api/timing/admin/agent-types"))!);
        var borrowed = await GetAdminAsync(admin, other.Id);
        Assert.NotNull(borrowed.Schema);
        Assert.False(borrowed.Schema!.ReportedByThisAgent);
        Assert.Equal("X2", borrowed.Schema.AgentType);
    }

    [Fact]
    public async Task ExpectedAgentType_IsKeptOrClearedUntilTheAgentReports()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "expected-type", agentType: " Legacy ");
        Assert.Equal("Legacy", installation.AgentType);
        var path = $"/api/timing/admin/installations/{installation.Id}";

        // Null keeps it (clients that don't know the field), empty clears it.
        Assert.Equal("Legacy", (await UpdateAsync(admin, path, new SaveInstallationRequest(null, "expected-type", "MyLaps_X2", "Kept"))).AgentType);
        Assert.Null((await UpdateAsync(admin, path, new SaveInstallationRequest(null, "expected-type", "MyLaps_X2", "Cleared", AgentType: ""))).AgentType);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path,
            new SaveInstallationRequest(null, "expected-type", "MyLaps_X2", "Long", AgentType: new string('x', 65)))).StatusCode);

        // Once the agent reported its capabilities, its own type wins.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            await storage.Set<Installation>().Where(i => i.Id == installation.Id).ExecuteUpdateAsync(set => set
                .SetProperty(i => i.AgentType, "P3").SetProperty(i => i.CapabilitiesReportedAt, DateTime.UtcNow));
        }
        Assert.Equal("P3", (await UpdateAsync(admin, path, new SaveInstallationRequest(null, "expected-type", "MyLaps_X2", "Ignored", AgentType: "Legacy"))).AgentType);
    }

    private static async Task<InstallationDTO> UpdateAsync(HttpClient admin, string path, SaveInstallationRequest request)
    {
        var response = await admin.PutAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InstallationDTO>())!;
    }

    [Fact]
    public async Task SchemaReport_RefusesMalformedKeywords()
    {
        using var admin = factory.CreateClient();
        using var agent = AgentClient("10.1.0.5");
        var (_, secret) = await EnrolledAgentAsync(admin, agent, "malformed-schema-agent");
        var malformed = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object>
            {
                ["group"] = new Dictionary<string, object>
                {
                    ["type"] = "object", [AgentConfiguration.Keywords.Secret] = true,
                    ["properties"] = new Dictionary<string, object> { ["host"] = new { type = "string" } }
                },
                ["tokens"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string", [AgentConfiguration.Keywords.Secret] = true }
                },
                ["name"] = new Dictionary<string, object> { ["type"] = "string", ["minLength"] = "ten", ["pattern"] = 5 },
                ["typo"] = new Dictionary<string, object> { ["type"] = "strnig" },
                ["size"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = "small" },
                ["flag"] = new Dictionary<string, object> { ["type"] = "boolean", [AgentConfiguration.Keywords.Restart] = "yes" }
            }
        });
        var response = await ReportSchemaAsync(agent, secret, new AgentConfigurationSchemaReportV1
        {
            AgentType = "X2", AgentVersion = "2.9.0", Sections = new() { ["x2"] = malformed }
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        foreach (var expected in new[]
                 {
                     "x2.group: only string settings can be secret", "x2.tokens[]: secret and restart apply to the whole setting",
                     "x2.name: minLength must be a whole number", "x2.name: pattern must be text", "x2.typo: type must be one of",
                     "x2.size: minimum must be a number", $"x2.flag: {AgentConfiguration.Keywords.Restart} must be true or false"
                 })
            Assert.Contains(expected, body);
    }

    [Fact]
    public async Task Save_HandlesNullablesGroupedSecretsAndObsoleteSecrets()
    {
        using var admin = factory.CreateClient();
        using var agent = AgentClient("10.1.0.6");
        var (installation, secret) = await EnrolledAgentAsync(admin, agent, "grouped-config-agent");
        JsonElement Schema(bool withPassword, int passwordMinLength = 1, bool labelSecret = false)
        {
            var decoder = new Dictionary<string, object> { ["host"] = new { type = "string" } };
            if (withPassword)
                decoder["password"] = new Dictionary<string, object>
                {
                    ["type"] = "string", [AgentConfiguration.Keywords.Secret] = true, ["minLength"] = passwordMinLength
                };
            return JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object>
                {
                    ["decoder"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = decoder, ["required"] = new[] { "host" } },
                    ["note"] = new Dictionary<string, object> { ["type"] = new[] { "string", "null" } },
                    ["tags"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = new { type = new[] { "string", "null" } } },
                    ["mode"] = new Dictionary<string, object> { ["type"] = new[] { "string", "null" }, ["enum"] = new[] { "Fast", "Slow" } },
                    ["count"] = new Dictionary<string, object> { ["type"] = "integer", ["maximum"] = 9007199254740992 },
                    ["label"] = new Dictionary<string, object> { ["type"] = "string", [AgentConfiguration.Keywords.Secret] = labelSecret }
                },
                ["required"] = new[] { "note" }
            });
        }
        AgentConfigurationSchemaReportV1 X2Report(bool withPassword, int passwordMinLength = 1, bool labelSecret = false) =>
            new() { AgentType = "X2", AgentVersion = "2.9.0", Sections = new() { ["x2"] = Schema(withPassword, passwordMinLength, labelSecret) } };
        Dictionary<string, JsonElement> Values(object x2) => new() { ["x2"] = JsonSerializer.SerializeToElement(x2) };

        Assert.Equal(HttpStatusCode.NoContent, (await ReportSchemaAsync(agent, secret, X2Report(true))).StatusCode);

        // Null is not in the enum; integer bounds compare exactly; a new secret does not paper over a group given as text.
        var wrong = await SaveAsync(admin, installation.Id, Request(0,
            Values(new { decoder = "invalid", note = "n", mode = (string?)null, count = 9007199254740993L }), Secret("x2.decoder.password", "pw")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        var wrongBody = await wrong.Content.ReadAsStringAsync();
        foreach (var expected in new[] { "x2.decoder: must be a group", "x2.mode: must be one of", "x2.count: at most" })
            Assert.Contains(expected, wrongBody);
        var nullGroup = await SaveAsync(admin, installation.Id, Request(0, Values(new { decoder = (object?)null, note = "n" }),
            Secret("x2.decoder.password", "pw")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nullGroup.StatusCode);
        Assert.Contains("x2.decoder: a value is required", await nullGroup.Content.ReadAsStringAsync());

        // A required nullable set to null is present, and nullable array items accept null.
        var first = await SaveAsync(admin, installation.Id, Request(0,
            Values(new { decoder = new { host = "decoder" }, note = (string?)null, tags = new[] { "a", null } }),
            Secret("x2.decoder.password", "pw")));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // A kept secret inside an omitted group still needs that group's required settings.
        var omitted = await SaveAsync(admin, installation.Id, Request(1, Values(new { note = "n" })));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, omitted.StatusCode);
        Assert.Contains("x2.decoder.host: a value is required", await omitted.Content.ReadAsStringAsync());

        // Setting and clearing the same secret is refused.
        var both = await SaveAsync(admin, installation.Id, Request(1, Values(new { decoder = new { host = "decoder" }, note = "n" }),
            Secret("x2.decoder.password", "pw2"), clear: ["x2.decoder.password"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, both.StatusCode);
        Assert.Contains("x2.decoder.password: both set and cleared", await both.Content.ReadAsStringAsync());

        // A schema upgrade that tightens a kept secret is flagged, and saves ask for a new value.
        Assert.Equal(HttpStatusCode.NoContent, (await ReportSchemaAsync(agent, secret, X2Report(true, 10))).StatusCode);
        Assert.Contains("x2.decoder.password: at least 10 characters.", (await GetAdminAsync(admin, installation.Id)).Problems);
        var tightened = await SaveAsync(admin, installation.Id, Request(1, Values(new { decoder = new { host = "decoder" }, note = "n" })));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tightened.StatusCode);
        var tightenedBody = await tightened.Content.ReadAsStringAsync();
        Assert.Contains("x2.decoder.password: at least 10 characters", tightenedBody);
        Assert.DoesNotContain("\"pw\"", tightenedBody);

        // Once the agent drops the secret, Admin flags it and the next save removes it.
        Assert.Equal(HttpStatusCode.NoContent, (await ReportSchemaAsync(agent, secret, X2Report(false))).StatusCode);
        var flagged = await GetAdminAsync(admin, installation.Id);
        Assert.Contains(flagged.Problems, p => p.StartsWith("x2.decoder.password: no longer a secret setting", StringComparison.Ordinal));
        var pruned = await SaveAsync(admin, installation.Id, Request(1, Values(new { decoder = new { host = "decoder" }, note = "n" })));
        Assert.Equal(HttpStatusCode.OK, pruned.StatusCode);
        var version = (await pruned.Content.ReadFromJsonAsync<AgentConfigurationVersionDTO>())!;
        Assert.Empty(version.SecretKeys);
        Assert.Equal(["x2.decoder.password"], version.ChangedSecretKeys);
        var delivered = await GetConfigurationAsync(agent, secret);
        Assert.False(delivered.Sections["x2"].GetProperty("decoder").TryGetProperty("password", out _));
        Assert.Empty((await GetAdminAsync(admin, installation.Id)).Problems);

        // A setting that an upgrade makes secret is hidden from Admin, current and history, and flagged.
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(admin, installation.Id,
            Request(2, Values(new { decoder = new { host = "decoder" }, note = "n", label = "plain-value" })))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ReportSchemaAsync(agent, secret, X2Report(false, labelSecret: true))).StatusCode);
        var upgraded = await admin.GetStringAsync($"/api/timing/admin/installations/{installation.Id}/configuration");
        var history = await admin.GetStringAsync($"/api/timing/admin/installations/{installation.Id}/configuration/versions");
        Assert.DoesNotContain("plain-value", upgraded);
        Assert.DoesNotContain("plain-value", history);
        Assert.Contains((await GetAdminAsync(admin, installation.Id)).Problems,
            p => p.StartsWith("x2.label: now a secret setting but saved in plain text", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Configuration_IsForPlatformAdministratorsAndTheAgentOnly()
    {
        using var admin = factory.CreateClient();
        var installation = await CreateInstallationAsync(admin, "guarded-config-agent");
        using var facilityAdmin = factory.CreateClient();
        facilityAdmin.DefaultRequestHeaders.Add("X-Test-Role", "user");
        facilityAdmin.DefaultRequestHeaders.Add("X-Test-Grant", $"timing.manage|{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Forbidden, (await facilityAdmin.GetAsync($"/api/timing/admin/installations/{installation.Id}/configuration")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await facilityAdmin.PutAsJsonAsync(
            $"/api/timing/admin/installations/{installation.Id}/configuration", Request(0, LegacyValues()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/timing/admin/installations/{Guid.NewGuid()}/configuration")).StatusCode);

        using var agent = AgentClient("10.1.0.4");
        using var noSecret = new HttpRequestMessage(HttpMethod.Get, "/api/timing/agents/configuration");
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.SendAsync(noSecret)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReportSchemaAsync(agent, "vta_unknown", Report())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReportStatusAsync(agent, "vta_unknown",
            new AgentConfigurationStatusV1 { Version = 0, State = AgentConfiguration.States.WaitingForConfiguration })).StatusCode);
    }

    private static AgentConfigurationSchemaReportV1 Report(string agentType = "Legacy") => new()
    {
        AgentType = agentType,
        AgentVersion = "2.9.0-alpha.1",
        Sections = new() { [AgentConfiguration.AgentSection] = AgentSchema, ["legacy"] = LegacySchema }
    };

    private static Dictionary<string, JsonElement> LegacyValues(int pageSize = 1000) => new()
    {
        ["legacy"] = JsonSerializer.SerializeToElement(new
        {
            trackSlug = "sola-arena", cutoverUtc = "2026-07-01T10:00:00Z", pageSize, startupRetry = "00:00:30", mode = "Fast"
        }),
        ["agent"] = JsonSerializer.SerializeToElement(new { replay = new { chunkSize = 7, agentStoreEnabled = false }, logLevels = new[] { "Warning" } })
    };

    private static Dictionary<string, string> Secret(string path, string value) => new() { [path] = value };

    private static SaveAgentConfigurationRequest Request(int expected, Dictionary<string, JsonElement> values,
        Dictionary<string, string>? secrets = null, string? comment = null, List<string>? clear = null) =>
        new() { ExpectedVersion = expected, Values = values, Secrets = secrets, ClearSecrets = clear, Comment = comment };

    private static Task<HttpResponseMessage> SaveAsync(HttpClient admin, Guid installationId, SaveAgentConfigurationRequest request) =>
        admin.PutAsJsonAsync($"/api/timing/admin/installations/{installationId}/configuration", request);

    private static async Task<AgentConfigurationDTO> GetAdminAsync(HttpClient admin, Guid installationId) =>
        (await admin.GetFromJsonAsync<AgentConfigurationDTO>($"/api/timing/admin/installations/{installationId}/configuration"))!;

    private async Task SetProtocolAsync(Guid installationId, int version)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TimingDbContext>().Set<Installation>().Where(i => i.Id == installationId)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.ControlProtocolVersion, version));
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string path, string secret)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return request;
    }

    private static async Task<HttpResponseMessage> ReportSchemaAsync(HttpClient agent, string secret, AgentConfigurationSchemaReportV1 report)
    {
        using var request = Authorized(HttpMethod.Put, "/api/timing/agents/configuration/schema", secret);
        request.Content = JsonContent.Create(report);
        return await agent.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> ReportStatusAsync(HttpClient agent, string secret, AgentConfigurationStatusV1 status)
    {
        using var request = Authorized(HttpMethod.Post, "/api/timing/agents/configuration/status", secret);
        request.Content = JsonContent.Create(status);
        return await agent.SendAsync(request);
    }

    private static async Task<AgentConfigurationV1> GetConfigurationAsync(HttpClient agent, string secret)
    {
        using var request = Authorized(HttpMethod.Get, "/api/timing/agents/configuration", secret);
        var response = await agent.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AgentConfigurationV1>())!;
    }

    private HttpClient AgentClient(string address)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        return client;
    }

    private static async Task<InstallationDTO> CreateInstallationAsync(HttpClient admin, string agentId, string? agentType = null)
    {
        var created = await admin.PostAsJsonAsync("/api/timing/admin/installations",
            new SaveInstallationRequest(null, agentId, "MyLaps_X2", "Configuration test", AgentType: agentType));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<InstallationDTO>())!;
    }

    private static async Task<(InstallationDTO Installation, string Secret)> EnrolledAgentAsync(HttpClient admin, HttpClient agent, string agentId)
    {
        var installation = await CreateInstallationAsync(admin, agentId);
        var code = (await (await admin.PostAsync($"/api/timing/admin/installations/{installation.Id}/enrollment-code", null))
            .Content.ReadFromJsonAsync<EnrollmentCodeDTO>())!;
        var enrolled = await agent.PostAsJsonAsync("/api/timing/agents/enroll", new AgentEnrollRequest { EnrollmentCode = code.Code });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        return (installation, (await enrolled.Content.ReadFromJsonAsync<AgentEnrollmentDTO>())!.AgentSecret);
    }
}
