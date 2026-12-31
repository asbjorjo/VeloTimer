using System.Diagnostics;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Microsoft.AspNetCore.Authorization;
using SlimMessageBus;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Client;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Keycloak;
using VeloTime.WebUI.Mud.Client.ViewModel;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

public sealed class PlatformServiceTests
{
    private static readonly Guid AccessUserId = Guid.Parse("6f1d3c0a-2b7e-4d5f-9a8c-1e2f3a4b5c6d");
    private static readonly Guid GrantedObject = Guid.Parse("0b8f6a52-37a4-4f0e-9d1c-5a2b3c4d5e6f");
    private static readonly Guid OtherObject = Guid.Parse("7c1e2d3f-4a5b-4c6d-8e9f-0a1b2c3d4e5f");

    [Fact]
    public async Task WebUiUserInfo_CarriesTheAccessSnapshotToTheTicketAndTheClientPolicies()
    {
        const string scheme = "VeloTimeOIDC";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication().AddOpenIdConnect(scheme, options =>
        {
            options.ClientId = "velotime.webui";
            options.Authority = "https://keycloak.example/realms/velotime";
        });
        services.AddAdministrationAuthorization();
        var source = new FakeAccessSnapshotSource(new AccessPermissionEntry(AccessPermissions.TimingManage, AccessObjectTypes.Platform, null));
        UseSource(services, source);
        services.AddTransient<IClaimsTransformation, VeloTime.WebUI.Mud.Access.AccessClaimsTransformation>();
        var configuration = typeof(VeloTime.WebUI.Mud.OidcEvents).Assembly.GetType(
            "Microsoft.Extensions.DependencyInjection.CookieOidcServiceCollectionExtensions")!;
        configuration.GetMethod("ConfigureCookieOidc")!.Invoke(null,
            [services, CookieAuthenticationDefaults.AuthenticationScheme, scheme]);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>>().Get(scheme);
        // timing-admin is a former per-module realm role: on its own it grants nothing.
        using var userInfo = System.Text.Json.JsonDocument.Parse("""{"realm_access":{"roles":["velotime-user","timing-admin"]}}""");
        var identity = new ClaimsIdentity([new Claim("sub", AccessUserId.ToString())], "oidc");
        foreach (var action in options.ClaimActions)
        {
            action.Run(userInfo.RootElement, identity, options.ClaimsIssuer ?? options.Authority!);
        }

        var transformation = provider.GetRequiredService<IClaimsTransformation>();
        var principal = await transformation.TransformAsync(new ClaimsPrincipal(identity));
        var ticket = new AuthenticationTicket(principal, CookieAuthenticationDefaults.AuthenticationScheme);
        var restored = TicketSerializer.Default.Deserialize(TicketSerializer.Default.Serialize(ticket))!;

        Assert.True(options.GetClaimsFromUserInfoEndpoint);
        Assert.Contains("timing-admin", AdministrationAuthorization.RealmRoles(restored.Principal));
        var carried = AccessClaims.FromClaims(restored.Principal);
        Assert.False(carried.PlatformAdministrator);
        var entry = Assert.Single(carried.Permissions);
        Assert.Equal((AccessPermissions.TimingManage, AccessObjectTypes.Platform, (Guid?)null), (entry.Permission, entry.ObjectType, entry.ObjectId));
        Assert.Equal(1, source.Calls);
        // The loaded marker survives the cookie, so a restored ticket is not transformed (or looked up) again.
        Assert.Same(restored.Principal, await transformation.TransformAsync(restored.Principal));
        Assert.Equal(1, source.Calls);

        var authorization = ClientAuthorization();
        Assert.True((await authorization.AuthorizeAsync(restored.Principal, VeloTime.WebUI.Mud.Client.AdministrationPolicies.Timing)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(restored.Principal, VeloTime.WebUI.Mud.Client.AdministrationPolicies.TimingLink)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(restored.Principal, VeloTime.WebUI.Mud.Client.AdministrationPolicies.Facilities)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(restored.Principal, VeloTime.WebUI.Mud.Client.AdministrationPolicies.TransponderStatusAdmin)).Succeeded);
    }

    [Theory]
    [InlineData("velotime-admin", false, true, "", System.Net.HttpStatusCode.OK, "Development", "https://development.veloti.me")]
    [InlineData("statistics-processor", false, false, AccessPermissions.TimingOwnershipRead + "," + AccessPermissions.NotificationsSend, System.Net.HttpStatusCode.Forbidden, "Development", "https://development.veloti.me")]
    [InlineData("timing-admin", false, false, "", System.Net.HttpStatusCode.Forbidden, "Development", "https://development.veloti.me")]
    [InlineData("facilities-admin", false, false, "", System.Net.HttpStatusCode.Forbidden, "Development", "https://development.veloti.me")]
    [InlineData("velotime-user", false, false, "", System.Net.HttpStatusCode.Forbidden, "Development", "https://development.veloti.me")]
    [InlineData("velotime-user", true, false, AccessPermissions.TimingManage, System.Net.HttpStatusCode.OK, "Development", "https://development.veloti.me")]
    [InlineData("velotime-user", true, false, AccessPermissions.TimingManage, System.Net.HttpStatusCode.OK, "Production", "https://veloti.me")]
    [InlineData("velotime-admin", false, true, "", System.Net.HttpStatusCode.OK, "Production", "https://veloti.me")]
    [InlineData("velotime-admin", false, true, "", System.Net.HttpStatusCode.OK, "Staging", "https://preview.example")]
    public async Task ApiBearerAuthentication_ResolvesTheAccessSnapshotFromTheToken(string role, bool timingGrant, bool platformAdministrator,
        string permissions, System.Net.HttpStatusCode timingStatus, string environment, string audience)
    {
        const string issuer = "https://keycloak.example/realms/velotime";
        var key = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Security.Cryptography.RandomNumberGenerator.GetBytes(64));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Configuration["ConnectionStrings:keycloak"] = issuer;
        builder.Configuration["OIDC_AUDIENCE"] = audience;
        builder.AddModuleAuthentication();
        var source = timingGrant
            ? new FakeAccessSnapshotSource(new AccessPermissionEntry(AccessPermissions.TimingManage, AccessObjectTypes.Platform, null))
            : new FakeAccessSnapshotSource();
        UseSource(builder.Services, source);
        builder.Services.Configure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(
            Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration { Issuer = issuer };
                options.Configuration.SigningKeys.Add(key);
            });
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/snapshot", (ClaimsPrincipal user, IAccessSnapshotResolver resolver, CancellationToken ct) => resolver.GetAsync(user, ct))
            .RequireAuthorization();
        app.MapGet("/timing", () => "allowed").RequireAuthorization(AccessPolicies.Timing);
        await app.StartAsync();
        using var client = app.GetTestClient();
        var descriptor = new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(key, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = AccessUserId.ToString(),
                ["realm_access"] = System.Text.Json.JsonSerializer.SerializeToElement(new { roles = new[] { role } })
            }
        };
        var tokenHandler = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler();
        client.DefaultRequestHeaders.Authorization = new("Bearer", tokenHandler.CreateToken(descriptor));

        var response = await client.GetAsync("/snapshot");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var snapshot = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<AccessSnapshotDTO>(response.Content))!;
        Assert.Equal(platformAdministrator, snapshot.PlatformAdministrator);
        Assert.Equal(permissions.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(),
            snapshot.Permissions.Select(entry => entry.Permission).Order());
        Assert.All(snapshot.Permissions, entry => Assert.Equal(AccessObjectTypes.Platform, entry.ObjectType));
        Assert.Equal(timingStatus, (await client.GetAsync("/timing")).StatusCode);
        // Every human caller's grants are looked up, the break-glass role too (coach grants an admin gave themselves);
        // the realm role alone still makes the platform admin, so an unavailable Access never locks it out. A service
        // role marks a service account (pod-token clients carry no preferred_username), which has no grants to load.
        if (AccessRealmRoles.ServicePermissions.ContainsKey(role)) Assert.Equal(0, source.Calls);
        else Assert.True(source.Calls > 0, "The caller's grants were never loaded.");

        foreach (var invalidAudience in new[] { "untrusted-api", "velotime.api", "https://another-environment.example", audience + "/", null })
        {
            descriptor.Audience = invalidAudience;
            client.DefaultRequestHeaders.Authorization = new("Bearer", tokenHandler.CreateToken(descriptor));
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await client.GetAsync("/snapshot")).StatusCode);
        }
    }

    [Fact]
    public async Task ApiBearerAuthentication_LimitsTokensExchangedForAiAssistantsToMcpReads()
    {
        // docs/mcp-server-plan.md "Calling the APIs": the MCP server's exchanged tokens (azp velotime.mcp.server) reach
        // only what an mcp:read personal access token reaches; other clients' tokens are unaffected.
        const string issuer = "https://keycloak.example/realms/velotime";
        const string audience = "https://veloti.me";
        var key = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Security.Cryptography.RandomNumberGenerator.GetBytes(64));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration["ConnectionStrings:keycloak"] = issuer;
        builder.Configuration["OIDC_AUDIENCE"] = audience;
        builder.AddModuleAuthentication();
        UseSource(builder.Services, new FakeAccessSnapshotSource());
        builder.Services.Configure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(
            Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration { Issuer = issuer };
                options.Configuration.SigningKeys.Add(key);
            });
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/riders/read", () => "read").RequireAuthorization().AllowPersonalToken(VeloTime.Module.Access.Interface.Data.PersonalTokenScopes.McpRead);
        app.MapGet("/live", () => "live").RequireAuthorization().AllowPersonalToken();
        app.MapPut("/me/write", () => "written").RequireAuthorization();
        await app.StartAsync();
        using var client = app.GetTestClient();

        string Token(string azp) => new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(
            new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
            {
                Issuer = issuer,
                Audience = audience,
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(key, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256),
                Claims = new Dictionary<string, object> { ["sub"] = AccessUserId.ToString(), ["azp"] = azp },
            });

        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(McpDelegatedTokens.ExchangeClientId));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/riders/read")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await client.GetAsync("/live")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await client.PutAsync("/me/write", null)).StatusCode);

        client.DefaultRequestHeaders.Authorization = new("Bearer", Token("velotime.webui"));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.PutAsync("/me/write", null)).StatusCode);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task ApiBearerAuthentication_RequiresExplicitValidAudience(string environment)
    {
        foreach (var audience in new[] { null, "", " ", "velotime.api", "ftp://example.com", "https://user:password@example.com", "https://example.com?query=value", "https://example.com#fragment", " https://example.com " })
        {
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                EnvironmentName = environment,
                DisableDefaults = true
            });
            builder.Configuration["OIDC_AUDIENCE"] = audience;
            builder.Configuration["ConnectionStrings:keycloak"] = "https://keycloak.example/realms/velotime";
            builder.AddModuleAuthentication();
            using var host = builder.Build();

            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
            Assert.Contains("OIDC_AUDIENCE", exception.Message);
        }
    }

    private const string AllPolicies = AccessPolicies.Facilities + "," + AccessPolicies.Timing + "," + AccessPolicies.Statistics + "," +
        AccessPolicies.Displays + "," + AccessPolicies.TimingLink + "," + AccessPolicies.References + "," + AccessPolicies.OwnershipRead + "," +
        AccessPolicies.TransponderStatus + "," + AccessPolicies.Notifications + "," + AccessPolicies.Access + "," +
        AccessPolicies.Installations + "," + AccessPolicies.TimingView + "," + AccessPolicies.TranspondersSeen + "," + AccessPolicies.EntriesModerate + "," + AccessPolicies.FacilitySubscriptions + "," + AccessPolicies.NotificationsSend + "," + AccessPolicies.FacilityOverview + "," + AccessPolicies.SessionsExport + "," + AccessPolicies.Messaging + "," +
        AccessPolicies.Challenges + "," + AccessPolicies.ScoresRead + "," + AccessPolicies.BugReports;

    [Theory]
    [InlineData("velotime-admin", true, "", AllPolicies)]
    [InlineData("statistics-processor", false, AccessPermissions.TimingOwnershipRead + "," + AccessPermissions.NotificationsSend,
        AccessPolicies.OwnershipRead + "," + AccessPolicies.NotificationsSend + "," + AccessPolicies.References)]
    [InlineData("export-api", false, AccessPermissions.SessionsExport + "," + AccessPermissions.NotificationsSend,
        AccessPolicies.NotificationsSend + "," + AccessPolicies.SessionsExport + "," + AccessPolicies.References)]
    [InlineData("challenges-api", false, AccessPermissions.ScoresRead + "," + AccessPermissions.NotificationsSend,
        AccessPolicies.ScoresRead + "," + AccessPolicies.NotificationsSend + "," + AccessPolicies.References)]
    [InlineData("facilities-admin", false, "", "")]
    [InlineData("timing-admin", false, "", "")]
    [InlineData("statistics-admin", false, "", "")]
    [InlineData("displays-admin", false, "", "")]
    [InlineData("velotime-user", false, "", "")]
    public async Task AdministrationPolicies_FollowTheRealmSnapshotWithoutGrants(string realmRole, bool platformAdministrator, string permissions, string allowed)
    {
        var principal = User(realmRole);
        var realm = AdministrationAuthorization.RealmSnapshot(principal);
        Assert.Equal(AccessUserId, realm.UserId);
        Assert.Equal(platformAdministrator, realm.PlatformAdministrator);
        Assert.Equal(permissions.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(), realm.Permissions.Select(entry => entry.Permission).Order());
        Assert.All(realm.Permissions, entry => Assert.Equal((AccessObjectTypes.Platform, (Guid?)null), (entry.ObjectType, entry.ObjectId)));

        using var provider = AccessServices(new FakeAccessSnapshotSource());
        await AssertPolicies(provider.GetRequiredService<IAuthorizationService>(), principal, allowed);
        await AssertPolicies(ClientAuthorization(), Client(realm), allowed);
        Assert.Empty(principal.FindAll(ClaimTypes.Role));
    }

    [Theory]
    [InlineData(AccessRoles.PlatformAdmin, AccessObjectTypes.Platform, AllPolicies)]
    [InlineData(AccessRoles.StatisticsDefinitionsAdmin, AccessObjectTypes.Platform, AccessPolicies.Statistics + "," + AccessPolicies.References)]
    // Grants on one object satisfy the entry gates (Anywhere policies) only; the platform policies need a platform grant.
    [InlineData(AccessRoles.FacilityAdmin, AccessObjectTypes.Facility, AccessPolicies.Facilities + "," + AccessPolicies.Displays + "," +
        AccessPolicies.TimingLink + "," + AccessPolicies.Access + "," + AccessPolicies.Installations + "," + AccessPolicies.TimingView + "," +
        AccessPolicies.TranspondersSeen + "," + AccessPolicies.EntriesModerate + "," + AccessPolicies.Notifications + "," + AccessPolicies.References + "," +
        AccessPolicies.FacilityOverview + "," + AccessPolicies.Challenges)]
    [InlineData(AccessRoles.FacilityDisplayAdmin, AccessObjectTypes.Facility, AccessPolicies.Displays + "," + AccessPolicies.References + "," + AccessPolicies.FacilityOverview)]
    [InlineData(AccessRoles.FacilityTimingViewer, AccessObjectTypes.Facility,
        AccessPolicies.TimingView + "," + AccessPolicies.TranspondersSeen + "," + AccessPolicies.References + "," + AccessPolicies.FacilityOverview)]
    [InlineData(AccessRoles.Coach, AccessObjectTypes.Rider, AccessPolicies.References)]
    public async Task AdministrationPolicies_FollowGrantsOnServerAndClientAlike(string role, string objectType, string allowed)
    {
        Guid? objectId = objectType == AccessObjectTypes.Platform ? null : GrantedObject;
        var grants = AccessRoles.Find(role)!.Permissions.Select(permission => new AccessPermissionEntry(permission, objectType, objectId)).ToArray();
        var source = new FakeAccessSnapshotSource(grants);
        using var provider = AccessServices(source);
        var server = provider.GetRequiredService<IAuthorizationService>();
        var principal = User("velotime-user");

        await AssertPolicies(server, principal, allowed);
        Assert.True(source.Calls > 0);
        await AssertPolicies(ClientAuthorization(), Client(new AccessSnapshotDTO { UserId = AccessUserId, Permissions = [.. grants] }), allowed);

        foreach (var permission in AccessPermissions.All)
        {
            var held = grants.Any(grant => grant.Permission == permission);
            Assert.Equal(held, (await server.AuthorizeAsync(principal, new AccessScope(objectType, objectId),
                AdministrationAuthorization.Permission(permission))).Succeeded);
            if (objectType == AccessObjectTypes.Platform) continue;
            Assert.False((await server.AuthorizeAsync(principal, new AccessScope(objectType, OtherObject),
                AdministrationAuthorization.Permission(permission))).Succeeded);
            Assert.False((await server.AuthorizeAsync(principal, null, AdministrationAuthorization.Permission(permission))).Succeeded);
        }
    }

    [Fact]
    public async Task ClientPolicies_ReadOnlyAccessClaims()
    {
        // The client no longer reads realm roles or the former velotime_permission claims; the server's
        // AccessClaimsTransformation is the only way a snapshot reaches it.
        var legacy = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", AccessUserId.ToString()),
            new Claim("realm_access", System.Text.Json.JsonSerializer.Serialize(new { roles = new[] { "velotime-admin" } })),
            new Claim("velotime_permission", "velotime.admin")
        ], "test"));
        var client = ClientAuthorization();
        await AssertPolicies(client, legacy, "");
        await AssertPolicies(client, Client(new AccessSnapshotDTO { UserId = AccessUserId, PlatformAdministrator = true }), AllPolicies);
    }

    [Fact]
    public async Task ServerAndClientPolicies_MatchTheSharedPolicyTable()
    {
        var names = AccessPolicies.All.Select(policy => policy.Name).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(names.Order(), AllPolicies.Split(',').Order());
        // Servers use AccessPolicies directly; the former AdministrationAuthorization aliases are gone (phase 4).
        Assert.Empty(Constants(typeof(AdministrationAuthorization)));
        Assert.Subset(names.ToHashSet(), Constants(typeof(VeloTime.WebUI.Mud.Client.AdministrationPolicies)).ToHashSet());

        var client = new AuthorizationOptions();
        VeloTime.WebUI.Mud.Client.AdministrationPolicies.Configure(client);
        using var provider = AccessServices(new FakeAccessSnapshotSource());
        var server = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        foreach (var name in names)
        {
            Assert.NotNull(client.GetPolicy(name));
            Assert.NotNull(await server.GetPolicyAsync(name));
        }
    }

    [Theory]
    [InlineData("service-account-velotime.export.api", null, true)]
    // Pod-token service clients keep only the service_account and velotime scopes: no preferred_username.
    [InlineData(null, "export-api", true)]
    [InlineData(null, "statistics-processor", true)]
    [InlineData("rider", "velotime-admin", false)]
    [InlineData(null, null, false)]
    public void IsServiceAccount_FollowsTheUsernameOrAServiceRole(string? username, string? realmRole, bool expected)
    {
        List<Claim> claims = [new("sub", AccessUserId.ToString())];
        if (username is not null) claims.Add(new Claim("preferred_username", username));
        if (realmRole is not null)
            claims.Add(new Claim("realm_access", System.Text.Json.JsonSerializer.Serialize(new { roles = new[] { realmRole } })));
        Assert.Equal(expected, AdministrationAuthorization.IsServiceAccount(new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("null")]
    [InlineData("{\"roles\":\"velotime-admin\"}")]
    [InlineData("{\"roles\":[null,1,{}]}")]
    public void RealmSnapshot_IgnoresMalformedRealmAccess(string realmAccess)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("realm_access", realmAccess)], "test"));
        Assert.Empty(AdministrationAuthorization.RealmRoles(principal));
        var snapshot = AdministrationAuthorization.RealmSnapshot(principal);
        Assert.False(snapshot.PlatformAdministrator);
        Assert.Empty(snapshot.Permissions);
    }

    [Fact]
    public async Task PermissionPolicies_RejectUnauthenticatedIdentity()
    {
        var source = new FakeAccessSnapshotSource(new AccessPermissionEntry(AccessPermissions.TimingManage, AccessObjectTypes.Platform, null));
        using var provider = AccessServices(source);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", AccessUserId.ToString()),
            new Claim("realm_access", System.Text.Json.JsonSerializer.Serialize(new { roles = new[] { "velotime-admin" } })),
            new Claim(AccessClaims.ClaimType, AccessClaims.PlatformAdministratorValue)
        ]));
        Assert.Empty(AdministrationAuthorization.RealmRoles(principal));
        Assert.False((await provider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(principal, AccessPolicies.Timing)).Succeeded);
        Assert.False((await ClientAuthorization().AuthorizeAsync(principal, AccessPolicies.Timing)).Succeeded);
        Assert.Equal(0, source.Calls);
    }

    private static ClaimsPrincipal User(params string[] realmRoles) => new(new ClaimsIdentity([
        new Claim("sub", AccessUserId.ToString()),
        new Claim("realm_access", System.Text.Json.JsonSerializer.Serialize(new { roles = realmRoles }))
    ], "test"));

    private static ClaimsPrincipal Client(AccessSnapshotDTO snapshot) =>
        new(new ClaimsIdentity([new Claim("sub", AccessUserId.ToString()), .. AccessClaims.ToClaims(snapshot)], "test"));

    private static IAuthorizationService ClientAuthorization()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore(VeloTime.WebUI.Mud.Client.AdministrationPolicies.Configure);
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    private static ServiceProvider AccessServices(IAccessSnapshotSource source)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdministrationAuthorization();
        UseSource(services, source);
        return services.BuildServiceProvider();
    }

    private static void UseSource(IServiceCollection services, IAccessSnapshotSource source)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IAccessSnapshotSource)).ToList()) services.Remove(descriptor);
        services.AddSingleton(source);
    }

    private static async Task AssertPolicies(IAuthorizationService authorization, ClaimsPrincipal principal, string allowed)
    {
        var expected = allowed.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        foreach (var policy in AccessPolicies.All)
            Assert.True(expected.Contains(policy.Name) == (await authorization.AuthorizeAsync(principal, policy.Name)).Succeeded,
                $"{policy.Name} should {(expected.Contains(policy.Name) ? "succeed" : "fail")}.");
    }

    private static IEnumerable<string> Constants(Type type) => type.GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!);

    private sealed class FakeAccessSnapshotSource(params AccessPermissionEntry[] grants) : IAccessSnapshotSource
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public bool Cacheable => false;

        public Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new AccessSnapshotDTO
            {
                UserId = AdministrationAuthorization.UserId(user) ?? Guid.Empty,
                Permissions = grants.Select(grant => new AccessPermissionEntry(grant.Permission, grant.ObjectType, grant.ObjectId)).ToList()
            });
        }
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task ServiceDefaults_MapsHealthAndAlivenessEndpointsInEveryEnvironment(string environment)
    {
        // Kubernetes readiness and liveness probes need them in production (docs/production-cluster-plan.md Part 2).
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.AddDefaultHealthChecks();
        await using var app = builder.Build();
        app.MapDefaultEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();

        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
        await app.StopAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenTelemetry_StartsWithSignalSpecificExporters(bool registerExportersFirst)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317";
        builder.Logging.AddFilter(_ => false);
        builder.Services.ConfigureAll<OtlpExporterOptions>(options => options.TimeoutMilliseconds = 10);

        if (!registerExportersFirst)
        {
            builder.ConfigureOpenTelemetry();
        }

        builder.Services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddOtlpExporter())
            .WithMetrics(metrics => metrics.AddOtlpExporter());
        builder.Logging.AddOpenTelemetry(logging => logging.AddOtlpExporter());

        if (registerExportersFirst)
        {
            builder.ConfigureOpenTelemetry();
        }

        using var host = builder.Build();
        await host.StartAsync();

        Assert.NotNull(host.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(host.Services.GetRequiredService<MeterProvider>());
        Assert.NotNull(host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OpenTelemetryTest"));
        var loggingOptions = host.Services.GetRequiredService<IOptions<OpenTelemetryLoggerOptions>>().Value;
        Assert.True(loggingOptions.IncludeFormattedMessage);
        Assert.True(loggingOptions.IncludeScopes);

        await host.StopAsync();
    }

    [Fact]
    public async Task OpenTelemetry_ExportsAllSignalsWithoutAutoInstrumentation()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4318";
        builder.ConfigureOpenTelemetry();
        using var handler = new TelemetryHttpHandler();
        builder.Services.ConfigureAll<OtlpExporterOptions>(options =>
        {
            options.Protocol = OtlpExportProtocol.HttpProtobuf;
            options.HttpClientFactory = () => new HttpClient(handler, disposeHandler: false);
        });
        builder.Services.AddOpenTelemetry()
            .WithTracing(tracing => tracing.AddSource("OpenTelemetryTest"))
            .WithMetrics(metrics => metrics.AddMeter("OpenTelemetryTest"));
        using (var host = builder.Build())
        {
            await host.StartAsync();

            using var source = new ActivitySource("OpenTelemetryTest");
            using (var activity = source.StartActivity("test"))
            {
                Assert.NotNull(activity);
            }
            using var meter = new System.Diagnostics.Metrics.Meter("OpenTelemetryTest");
            meter.CreateCounter<int>("test.counter").Add(1);
            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OpenTelemetryTest").LogInformation("Telemetry test");

            Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush());
            Assert.True(host.Services.GetRequiredService<MeterProvider>().ForceFlush());
            await host.StopAsync();
        }

        Assert.Contains("/v1/traces", handler.Paths);
        Assert.Contains("/v1/metrics", handler.Paths);
        Assert.Contains("/v1/logs", handler.Paths);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task OpenTelemetry_DoesNotAddExportersWithoutEndpoint(string? endpoint)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = endpoint;
        builder.Logging.AddFilter(_ => false);
        builder.ConfigureOpenTelemetry();
        builder.Services.AddOpenTelemetry().UseOtlpExporter();
        builder.Services.ConfigureAll<OtlpExporterOptions>(options => options.TimeoutMilliseconds = 10);
        using var host = builder.Build();

        await host.StartAsync();
        Assert.NotNull(host.Services.GetRequiredService<TracerProvider>());
        Assert.NotNull(host.Services.GetRequiredService<MeterProvider>());
        await host.StopAsync();
    }

    private sealed class TelemetryHttpHandler : HttpMessageHandler
    {
        public System.Collections.Concurrent.ConcurrentBag<string> Paths { get; } = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Send(request, cancellationToken));
    }

    [Fact]
    public void TelemetryAddLink_UsesDiagnosticIdHeader()
    {
        var traceId = ActivityTraceId.CreateRandom();
        var spanId = ActivitySpanId.CreateRandom();
        var diagnosticId = $"00-{traceId}-{spanId}-01";
        var context = TestProxy.Create<IConsumerContext>((method, _) => method.Name == "get_Headers"
            ? new Dictionary<string, object> { ["Diagnostic-Id"] = diagnosticId }
            : null);
        var activity = new Activity("consumer");

        Assert.Same(activity, activity.AddLink(context));
        Assert.Contains(activity.Links, link => link.Context.TraceId == traceId && link.Context.SpanId == spanId);
    }

    [Fact]
    public async Task WebUiAuthenticationEndpoints_NormalizeRedirectsAndSetChallengeActions()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
        builder.Services.AddAuthentication(options => options.DefaultChallengeScheme = TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { })
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(CookieAuthenticationDefaults.AuthenticationScheme, _ => { })
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("VeloTimeOIDC", _ => { });
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAntiforgery();
        app.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
            Results.Text(antiforgery.GetAndStoreTokens(context).RequestToken!));
        app.MapLoginAndLogout();
        await app.StartAsync();
        using var client = app.GetTestClient();

        var login = await client.GetAsync("/login?returnUrl=https%3A%2F%2Foutside.example%2Fprofile%3Ftab%3Dlinked");
        Assert.Equal("/profile?tab=linked", login.Headers.GetValues("X-Test-Redirect").Single());

        var password = await client.GetAsync("/changepass?returnUrl=profile");
        Assert.Equal("/profile", password.Headers.GetValues("X-Test-Redirect").Single());
        Assert.Equal("UPDATE_PASSWORD", password.Headers.GetValues("X-Test-Action").Single());

        var provider = await client.GetAsync("/addprovider/google?returnUrl=%2Fsettings");
        Assert.Equal("/settings", provider.Headers.GetValues("X-Test-Redirect").Single());
        Assert.Equal("idp_link:google", provider.Headers.GetValues("X-Test-Action").Single());

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["returnUrl"] = "https://outside.example/account"
        });
        var csrfResponse = await client.GetAsync("/csrf");
        var csrfToken = await csrfResponse.Content.ReadAsStringAsync();
        var cookies = csrfResponse.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';', 2)[0]);
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrfToken);
        TestAuthHandler.LastSignOutRedirect = null;
        var logout = await client.PostAsync("/logout", form);
        Assert.True(TestAuthHandler.LastSignOutRedirect == "/account", $"Status={logout.StatusCode}; redirect={TestAuthHandler.LastSignOutRedirect ?? "<none>"}; body={await logout.Content.ReadAsStringAsync()}");
        Assert.NotEqual(System.Net.HttpStatusCode.NotFound, logout.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task FacilityService_MapsAndOrdersFacilitiesLayoutsAndInstallations()
    {
        var facilityId = Guid.NewGuid();
        var facility = new FacilityDTO { Id = facilityId, Name = "North track", TimeZone = "Europe/Oslo", Layouts = [Guid.NewGuid()] };
        var facilities = TestProxy.Create<IFacilitiesClient>((method, _) => method.Name switch
        {
            nameof(IFacilitiesClient.ListFacilitiesAsync) => new List<FacilityDTO>
            {
                new() { Id = Guid.NewGuid(), Name = "Zulu", TimeZone = "Pacific/Auckland", Layouts = [] },
                facility
            },
            nameof(IFacilitiesClient.GetFacilityAsync) => facility,
            nameof(IFacilitiesClient.GetCourseLayoutAsync) => LayoutWithId(facilityId, (Guid)_[0]!),
            nameof(IFacilitiesClient.ListFacilityLayoutsAsync) => new List<CourseLayoutDTO> { CreateLayout(facilityId) },
            _ => throw new NotSupportedException(method.Name)
        });
        var installation = CreateInstallation(facilityId);
        var timing = TestProxy.Create<ITimingClient>((method, _) => method.Name switch
        {
            nameof(ITimingClient.ListInstallationsAsync) => new List<Module.Timing.Client.InstallationDTO> { installation },
            _ => throw new NotSupportedException(method.Name)
        });
        using var cacheHost = new WebUiCacheTestHost(facilities);
        var service = new FacilityService(facilities, timing, cacheHost.Cache);

        var allFacilities = (await service.GetFacilitiesAsync(CancellationToken.None)).ToList();
        var layoutDetail = await service.GetCourseLayoutDetailAsync(Guid.NewGuid());
        var layouts = (await service.GetFacilityLayoutsAsync(facilityId, CancellationToken.None)).ToList();
        var installations = (await service.GetInstallationsAsync(facilityId, CancellationToken.None)).ToList();

        Assert.Equal("North track", allFacilities[0].Name);
        Assert.Equal(["Europe/Oslo", "Pacific/Auckland"], allFacilities.Select(f => f.TimeZone));
        Assert.Equal(1, layoutDetail.Segments.First().Order);
        Assert.Equal(Guid.Empty, layoutDetail.Segments.Single(segment => segment.Order == 2).StartPoint.TimingPoint);
        Assert.Equal("Start - Finish", layouts.Single().Segments.First().Name);
        Assert.Equal("North track", installations.Single().FacilityName);
    }

    [Fact]
    public async Task FacilityService_VisibleFacilitiesListOnlyWebsiteFacilitiesExceptForPlatformAdmins()
    {
        var open = Guid.NewGuid();
        var closed = Guid.NewGuid();
        var facilities = TestProxy.Create<IFacilitiesClient>((method, _) => method.Name switch
        {
            nameof(IFacilitiesClient.ListFacilitiesAsync) => new List<FacilityDTO>
            {
                new() { Id = open, Name = "Open", TimeZone = "Europe/Oslo", Layouts = [] },
                new() { Id = closed, Name = "Closed", TimeZone = "Europe/Oslo", Layouts = [] },
            },
            _ => throw new NotSupportedException(method.Name)
        });
        var timing = TestProxy.Create<ITimingClient>((method, _) => throw new NotSupportedException(method.Name));
        var visibility = new StaticVisibility(new VeloTime.Module.Facilities.Interface.Data.FacilityVisibilitySnapshot
        {
            Facilities = [new() { FacilityId = open, Website = true }, new() { FacilityId = closed, Website = true, WebsiteUntilUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }]
        });
        using var cacheHost = new WebUiCacheTestHost(facilities);
        var anonymous = new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };
        var service = new FacilityService(facilities, timing, cacheHost.Cache, visibility, anonymous);
        Assert.Equal(["Open"], (await service.GetVisibleFacilitiesAsync()).Select(facility => facility.Name));
        Assert.Equal(["Closed", "Open"], (await service.GetFacilitiesAsync(CancellationToken.None)).Select(facility => facility.Name));

        var admin = new Microsoft.AspNetCore.Http.HttpContextAccessor
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = TestAccessRendering.PlatformAdministrator() }
        };
        var adminService = new FacilityService(facilities, timing, cacheHost.Cache, visibility, admin);
        // Platform admins keep every facility; those without Website are marked for the pickers' "Disabled" label.
        Assert.Equal([("Closed", true), ("Open", false)],
            (await adminService.GetVisibleFacilitiesAsync()).Select(facility => (facility.Name, facility.WebsiteOff)));
        Assert.All(await adminService.GetFacilitiesAsync(CancellationToken.None), facility => Assert.False(facility.WebsiteOff));
        var disabled = (await adminService.GetVisibleFacilitiesAsync()).First();
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var localization = new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddLogging()
                .AddLocalization(options => options.ResourcesPath = "Resources").BuildServiceProvider();
            var labels = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<
                Microsoft.Extensions.Localization.IStringLocalizer<VeloTime.WebUI.Mud.Client.SharedResource>>(localization);
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en");
            Assert.Equal("Closed · Disabled", disabled.PickerName(labels));
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("nb-NO");
            Assert.Equal("Closed · Deaktivert", disabled.PickerName(labels));
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = culture; }

        // A signed-out BFF call: the Blazor authentication state has none outside a component and throws; the request's
        // anonymous user is used instead of failing the call (which the BFF answered with 502).
        // HttpContextAccessor keeps one shared slot: put the anonymous request back after the admin one above.
        anonymous.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        var bffAuthentication = new Microsoft.AspNetCore.Components.Server.ServerAuthenticationStateProvider();
        await Assert.ThrowsAsync<InvalidOperationException>(() => bffAuthentication.GetAuthenticationStateAsync());
        var signedOut = new FacilityService(facilities, timing, cacheHost.Cache, visibility, anonymous, bffAuthentication);
        Assert.Equal(["Open"], (await signedOut.GetVisibleFacilitiesAsync()).Select(facility => facility.Name));
        var noRequest = new FacilityService(facilities, timing, cacheHost.Cache, visibility, new Microsoft.AspNetCore.Http.HttpContextAccessor(), bffAuthentication);
        Assert.Equal(["Open"], (await noRequest.GetVisibleFacilitiesAsync()).Select(facility => facility.Name));
        // In a circuit the authentication state names the platform admin.
        var circuit = new Microsoft.AspNetCore.Components.Server.ServerAuthenticationStateProvider();
        circuit.SetAuthenticationState(Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(TestAccessRendering.PlatformAdministrator())));
        var circuitAdmin = new FacilityService(facilities, timing, cacheHost.Cache, visibility, anonymous, circuit);
        Assert.Equal(["Closed", "Open"], (await circuitAdmin.GetVisibleFacilitiesAsync()).Select(facility => facility.Name));

        // Statistics enforces visibility on the data; the picker falls back to every facility rather than none.
        visibility.Failure = new HttpRequestException("Facilities is down");
        Assert.Equal(["Closed", "Open"], (await service.GetVisibleFacilitiesAsync()).Select(facility => facility.Name));
    }

    private sealed class StaticVisibility(VeloTime.Module.Facilities.Interface.Data.FacilityVisibilitySnapshot snapshot)
        : VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility
    {
        public Exception? Failure { get; set; }

        public Task<VeloTime.Module.Facilities.Interface.Data.FacilityVisibilitySnapshot> GetAsync(CancellationToken cancellationToken = default) =>
            Failure is { } failure ? Task.FromException<VeloTime.Module.Facilities.Interface.Data.FacilityVisibilitySnapshot>(failure) : Task.FromResult(snapshot);
    }

    [Fact]
    public async Task TimingService_MapsInstallationDetailsAndUpdatePayload()
    {
        var facilityId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var timingPointId = Guid.NewGuid();
        Module.Timing.Client.InstallationDTO? updated = null;
        var facilities = TestProxy.Create<IFacilitiesClient>((method, _) => method.Name switch
        {
            nameof(IFacilitiesClient.GetFacilityAsync) => new FacilityDTO { Id = facilityId, Name = "Arena", Layouts = [] },
            nameof(IFacilitiesClient.ListFacilitiesAsync) => new List<FacilityDTO> { new() { Id = facilityId, Name = "Arena", TimeZone = "Europe/Oslo", Layouts = [] } },
            _ => throw new NotSupportedException(method.Name)
        });
        var apiInstallation = CreateInstallation(facilityId);
        apiInstallation.Id = installationId;
        apiInstallation.TimingPoints = [new Module.Timing.Client.TimingPointDTO { Id = timingPointId, Description = "Finish", SystemId = "loop-1" }];
        var timing = TestProxy.Create<ITimingClient>((method, args) => method.Name switch
        {
            nameof(ITimingClient.GetInstallationAsync) => apiInstallation,
            nameof(ITimingClient.ListInstallationsAsync) => new List<Module.Timing.Client.InstallationDTO> { apiInstallation },
            nameof(ITimingClient.UpdateInstallationAsync) => RecordUpdate(args, value => updated = value),
            _ => throw new NotSupportedException(method.Name)
        });
        using var cacheHost = new WebUiCacheTestHost(facilities, timing);
        var service = new TimingService(timing, cacheHost.Cache);

        var detail = await service.GetInstallationAsync(installationId);
        var installations = (await service.GetInstallationsAsync(CancellationToken.None)).ToList();
        await service.UpdateInstallationAsync(new InstallationView
        {
            Id = installationId,
            FacilityId = facilityId,
            AgentId = "agent-1",
            TimingSystem = "X2",
            Description = "Edited",
            TimingPoints = [new TimingPointView { Id = timingPointId, Description = "Finish", SystemId = "loop-1" }]
        });

        Assert.Equal("Arena", detail.FacilityName);
        Assert.Equal("Finish", Assert.Single(detail.TimingPoints).Description);
        Assert.Equal("Arena", installations.Single().FacilityName);
        Assert.Equal("Edited", updated!.Description);
        Assert.Equal(timingPointId, Assert.Single(updated.TimingPoints).Id);
    }

    [Fact]
    public async Task ProfileService_MapsLinkedAccountsAndDelegatesLinkActions()
    {
        var keycloak = TestProxy.Create<IKeycloakClient>((method, _) => method.Name switch
        {
            nameof(IKeycloakClient.GetAccountAsync) => new AccountRepresentation { Username = "rider" },
            nameof(IKeycloakClient.GetLinkedAccountsAsync) => new List<LinkedAccountRepresentation>
            {
                new() { Connected = true, Social = true, DisplayName = "Rider Account", ProviderName = "provider" }
            },
            nameof(IKeycloakClient.BuildLinkingUriAsync) => new AccountLinkUriRepresentation { AccountLinkUri = "https://identity/link" },
            nameof(IKeycloakClient.DeleteLinkedProviderAsync) => null,
            _ => throw new NotSupportedException(method.Name)
        });
        using var cacheHost = new WebUiCacheTestHost(keycloak);
        var service = new ProfileService(keycloak, cacheHost.Cache);

        Assert.Equal("rider", await service.GetUsernameAsync(CancellationToken.None));
        var linked = Assert.Single(await service.GetLinkedAccountsAsync(CancellationToken.None));
        Assert.True(linked.IsConnected);
        Assert.True(linked.IsSocial);
        Assert.Equal("Rider Account", linked.DisplayName);
        Assert.Equal("https://identity/link", await service.GetLinkAccountAsync("/profile", "provider"));
        await service.DeleteLinkedAccountAsync("provider");

        var calls = ((TestProxy)(object)keycloak).Calls;
        Assert.Contains(calls, call => call.Method.Name == nameof(IKeycloakClient.DeleteLinkedProviderAsync)
            && Equals(call.Arguments[0], "velotime") && Equals(call.Arguments[1], "provider"));
    }

    private static CourseLayoutDTO LayoutWithId(Guid facilityId, Guid id)
    {
        var layout = CreateLayout(facilityId);
        layout.Id = id;
        return layout;
    }

    private static CourseLayoutDTO CreateLayout(Guid facilityId)
    {
        return new CourseLayoutDTO
        {
            Id = Guid.NewGuid(),
            FacilityId = facilityId,
            Segments = [
                new SegmentDTO
                {
                    Id = Guid.NewGuid(), Order = 2, Length = 25,
                    Start = new CoursePointDTO { Id = Guid.NewGuid(), Name = "Finish" },
                    End = new CoursePointDTO { Id = Guid.NewGuid(), Name = "Start", TimingPointId = Guid.NewGuid() }
                },
                new SegmentDTO
                {
                    Id = Guid.NewGuid(), Order = 1, Length = 50,
                    Start = new CoursePointDTO { Id = Guid.NewGuid(), Name = "Start", TimingPointId = Guid.NewGuid() },
                    End = new CoursePointDTO { Id = Guid.NewGuid(), Name = "Finish", TimingPointId = Guid.NewGuid() }
                }
            ]
        };
    }

    private static Module.Timing.Client.InstallationDTO CreateInstallation(Guid facilityId)
    {
        return new Module.Timing.Client.InstallationDTO
        {
            Id = Guid.NewGuid(),
            FacilityId = facilityId,
            AgentId = "agent-1",
            Description = "Installation",
            TimingSystem = new Module.Timing.Client.TimingSystemDTO { Name = "X2" },
            TimingPoints = []
        };
    }

    private static object? RecordUpdate(object?[] args, Action<Module.Timing.Client.InstallationDTO> update)
    {
        update((Module.Timing.Client.InstallationDTO)args[1]!);
        return null;
    }

    public class TestProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = (_, _) => throw new NotSupportedException();
        public List<ProxyCall> Calls { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var method = targetMethod ?? throw new InvalidOperationException("Missing proxy method.");
            var arguments = args ?? [];
            Calls.Add(new ProxyCall(method, arguments));
            var result = Handler(method, arguments);
            if (method.ReturnType == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var resultType = method.ReturnType.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [result]);
            }

            return result;
        }

        public static T Create<T>(Func<MethodInfo, object?[], object?> handler) where T : class
        {
            var instance = DispatchProxy.Create<T, TestProxy>();
            ((TestProxy)(object)instance).Handler = handler;
            return instance;
        }
    }

    public sealed record ProxyCall(MethodInfo Method, object?[] Arguments);

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder), IAuthenticationSignOutHandler
    {
        public const string SchemeName = "TestAuth";
        public static string? LastSignOutRedirect { get; set; }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers["X-Test-Redirect"] = properties.RedirectUri ?? string.Empty;
            Response.Headers["X-Test-Action"] = properties.GetParameter<string>("kc_action") ?? string.Empty;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(AuthenticationProperties? properties)
        {
            LastSignOutRedirect = properties?.RedirectUri;
            return Task.CompletedTask;
        }
    }
}
