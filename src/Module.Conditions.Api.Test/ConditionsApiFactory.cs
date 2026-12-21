using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using VeloTime.Module.Facilities.Client;
using VeloTime.TestSupport;

namespace VeloTime.Module.Conditions.Api.Test;

/// <summary>The Conditions API over the test database, with signed test tokens, test Access grants and fake
/// Facilities. Nothing is fetched from MET.</summary>
/// <param name="websiteFacilities">When set, the facilities with Website in effect; otherwise the real snapshot reader.</param>
public sealed class ConditionsApiFactory(PostgresFixture database, ICollection<FacilityDTO> facilities,
    IReadOnlyCollection<Guid>? websiteFacilities = null) : WebApplicationFactory<Program>
{
    private readonly RSA signingKey = RSA.Create(2048);
    private const string Issuer = "https://issuer.example/realm";
    private const string Audience = "https://build.invalid";

    public HttpClient CreateClient(params Claim[] claims)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        if (claims.Length > 0)
        {
            var credentials = new SigningCredentials(new RsaSecurityKey(signingKey) { KeyId = "conditions-test-key" }, SecurityAlgorithms.RsaSha256);
            var now = DateTime.UtcNow;
            var token = new JwtSecurityToken(Issuer, Audience, claims, now.AddMinutes(-1), now.AddMinutes(5), credentials);
            client.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        }
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OIDC_AUDIENCE"] = Audience,
            ["ConnectionStrings:keycloak"] = Issuer,
            ["ConnectionStrings:velotimedb"] = database.ConnectionString,
            // Never connected: HybridCache is replaced with an in-memory one.
            ["ConnectionStrings:cache"] = "localhost:6379",
            ["Aspire:StackExchange:Redis:DisableHealthChecks"] = "true",
            ["Conditions:Met:Enabled"] = "false",
            // Configured so the observation routes answer; the worker that would call Frost is removed below.
            ["Conditions:Frost:ClientId"] = "test-client",
        }));
        builder.ConfigureTestServices(services =>
        {
            services.UseLegacyTestAccess();
            foreach (var worker in services.Where(service => service.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                         && service.ImplementationType?.Name is "FrostWorker" or "MetForecastWorker").ToArray())
                services.Remove(worker);
            RemoveAll<HybridCache>(services);
            services.AddHybridCache();
            RemoveAll<IFacilitiesClient>(services);
            services.AddSingleton(MetForecastFetcherPostgresTests.FacilitiesProxy.Create(facilities));
            if (websiteFacilities is not null)
            {
                RemoveAll<VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility>(services);
                services.AddSingleton<VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility>(new StaticVisibility(websiteFacilities));
            }
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Authority = null;
                options.MetadataAddress = string.Empty;
                options.ConfigurationManager = null;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = Issuer,
                    ValidAudience = Audience,
                    IssuerSigningKey = new RsaSecurityKey(signingKey.ExportParameters(false)) { KeyId = "conditions-test-key" },
                    ClockSkew = TimeSpan.Zero,
                };
            });
        });
    }

    private static void RemoveAll<T>(IServiceCollection services)
    {
        foreach (var registration in services.Where(service => service.ServiceType == typeof(T)).ToArray())
            services.Remove(registration);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) signingKey.Dispose();
        base.Dispose(disposing);
    }

    private sealed class StaticVisibility(IReadOnlyCollection<Guid> website) : VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility
    {
        public Task<VeloTime.Module.Facilities.Interface.Data.FacilityVisibilitySnapshot> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VeloTime.Module.Facilities.Interface.Data.FacilityVisibilitySnapshot
            {
                Facilities = website.Select(id => new VeloTime.Module.Facilities.Interface.Data.FacilityVisibilityEntry { FacilityId = id, Website = true }).ToList(),
            });
    }
}
