using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using VeloTime.Module.Displays.Storage;
using System.IdentityModel.Tokens.Jwt;
using VeloTime.Module.Common;
using VeloTime.TestSupport;

namespace VeloTime.Module.Displays.Api.Test;

public sealed class DisplaysApiFactory(PostgresFixture database) : WebApplicationFactory<Program>
{
    private readonly RSA signingKey = RSA.Create(2048);
    public const string Issuer = "https://issuer.example/realm";
    public const string Audience = "https://build.invalid";
    public string EnvironmentName { get; set; } = "Production";
    public TestReferences References { get; } = new();
    public FakeDependencies Dependencies { get; } = new();
    public RecordingHybridCache Cache { get; } = new();
    /// <summary>The Facilities visibility snapshot (starts the host).</summary>
    public TestFacilityVisibility Visibility => Services.GetRequiredService<VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility>() as TestFacilityVisibility
        ?? throw new InvalidOperationException("The test visibility is not registered.");

    public string CreateToken(params Claim[] claims)
    {
        var credentials = new SigningCredentials(
            new RsaSecurityKey(signingKey) { KeyId = "displays-test-key" }, SecurityAlgorithms.RsaSha256);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(Issuer, Audience, claims, now.AddMinutes(-1), now.AddMinutes(5), credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public void Authenticate(HttpClient client, params Claim[] claims) =>
        client.DefaultRequestHeaders.Authorization = new("Bearer", CreateToken(claims));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["OIDC_AUDIENCE"] = Audience,
                ["ConnectionStrings:keycloak"] = Issuer,
                ["ConnectionStrings:velotimedb"] = database.ConnectionString,
                // Never connected: the tests replace HybridCache with an in-memory FusionCache.
                ["ConnectionStrings:cache"] = "localhost:6379",
                ["Aspire:StackExchange:Redis:DisableHealthChecks"] = "true"
            }));
        builder.ConfigureTestServices(services =>
        {
            // Access snapshots from the test principal (former realm roles and permission claims).
            services.UseLegacyTestAccess();
            RemoveAll<IAdministrationReferences>(services);
            services.AddSingleton<IAdministrationReferences>(References);
            RemoveAll<HybridCache>(services);
            services.AddSingleton<HybridCache>(Cache);
            RemoveAll<VeloTime.Module.Statistics.Client.IStatisticsClient>(services);
            services.AddSingleton(Dependencies.StatisticsClient());
            RemoveAll<VeloTime.Module.Notifications.Client.INotificationsClient>(services);
            services.AddSingleton(Dependencies.NotificationsClient());
            RemoveAll<VeloTime.Module.Conditions.Client.IConditionsClient>(services);
            services.AddSingleton(Dependencies.ConditionsClient());
            RemoveAll<VeloTime.Module.Challenges.Client.IChallengesClient>(services);
            services.AddSingleton(Dependencies.ChallengesClient());
            RemoveAll<VeloTime.Module.Facilities.Client.IFacilitiesClient>(services);
            services.AddSingleton(Dependencies.FacilitiesClient());
            RemoveAll<VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility>(services);
            services.AddSingleton<VeloTime.Module.Facilities.Interface.Data.IFacilityVisibility>(provider => new TestFacilityVisibility(provider));
            var contextRegistrations = new[]
            {
                typeof(DisplaysDbContext), typeof(DbContextOptions<DisplaysDbContext>),
                typeof(IDbContextOptionsConfiguration<DisplaysDbContext>)
            };
            foreach (var registration in services.Where(service => contextRegistrations.Contains(service.ServiceType)).ToArray())
                services.Remove(registration);
            services.AddDbContext<DisplaysDbContext>(options => options
                .UseNpgsql(database.ConnectionString, postgres =>
                    postgres.MigrationsHistoryTable("__ef_migrations_history", "ef"))
                .UseSnakeCaseNamingConvention());

            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Authority = null;
                options.MetadataAddress = string.Empty;
                options.ConfigurationManager = null;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = Issuer,
                    ValidateAudience = true,
                    ValidAudience = Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new RsaSecurityKey(signingKey.ExportParameters(false))
                        { KeyId = "displays-test-key" },
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
            });
        });
    }

    /// <summary>
    /// Local RemoveAll: both generated clients declare a Microsoft.Extensions.DependencyInjection.Extensions class,
    /// which hides the namespace of the same name.
    /// </summary>
    private static void RemoveAll<T>(IServiceCollection services)
    {
        foreach (var registration in services.Where(service => service.ServiceType == typeof(T)).ToArray())
            services.Remove(registration);
    }

    public HttpClient CreateContractClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    /// <summary>Facilities lookups: every facility exists unless listed as missing.</summary>
    public sealed class TestReferences : IAdministrationReferences
    {
        public HashSet<Guid> MissingFacilities { get; } = [];
        public bool Unavailable { get; set; }
        public List<Guid> FacilityLookups { get; } = [];

        public Task<EntityReference?> GetAsync(string module, string kind, Guid id, CancellationToken cancellationToken)
        {
            Assert.Equal(("facilities", "facilities"), (module, kind));
            if (Unavailable) throw new ReferenceUnavailableException();
            lock (FacilityLookups) FacilityLookups.Add(id);
            return Task.FromResult<EntityReference?>(MissingFacilities.Contains(id) ? null : new(id, id));
        }

        public Task<DependencySummary> GetDependenciesAsync(string module, string kind, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) signingKey.Dispose();
        base.Dispose(disposing);
    }
}
