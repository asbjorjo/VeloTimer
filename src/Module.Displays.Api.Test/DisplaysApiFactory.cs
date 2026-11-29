using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using VeloTime.Module.Displays.Storage;
using System.IdentityModel.Tokens.Jwt;
using VeloTime.Module.Common;

namespace VeloTime.Module.Displays.Api.Test;

public sealed class DisplaysApiFactory(PostgresFixture database) : WebApplicationFactory<Program>
{
    private readonly RSA signingKey = RSA.Create(2048);
    public const string Issuer = "https://issuer.example/realm";
    public const string Audience = "https://build.invalid";
    public string EnvironmentName { get; set; } = "Production";
    public TestReferences References { get; } = new();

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
                ["ConnectionStrings:velotimedb"] = database.ConnectionString
            }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdministrationReferences>();
            services.AddSingleton<IAdministrationReferences>(References);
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
