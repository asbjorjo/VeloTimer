using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using VeloTime.Module.Access.Storage;
using ZiggyCreatures.Caching.Fusion;

namespace VeloTime.Module.Access.Api.Test;

public sealed class AccessApiFactory(PostgresFixture database) : WebApplicationFactory<Program>
{
    private readonly RSA signingKey = RSA.Create(2048);
    public const string Issuer = "https://issuer.example/realm";
    public const string Audience = "https://build.invalid";
    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    /// <summary>A bearer for a user with the given realm roles.</summary>
    public string CreateToken(Guid userId, params string[] realmRoles) => CreateToken(userId, new Dictionary<string, string>(), realmRoles);

    /// <summary>A bearer for a user with extra token claims (for example <c>name</c> or <c>preferred_username</c>).</summary>
    public string CreateToken(Guid userId, IReadOnlyDictionary<string, string> extraClaims, params string[] realmRoles)
    {
        var credentials = new SigningCredentials(new RsaSecurityKey(signingKey) { KeyId = "access-test-key" }, SecurityAlgorithms.RsaSha256);
        var claims = new List<Claim> { new("sub", userId.ToString()) };
        claims.AddRange(extraClaims.Select(claim => new Claim(claim.Key, claim.Value)));
        if (realmRoles.Length > 0)
            claims.Add(new Claim("realm_access", JsonSerializer.Serialize(new { roles = realmRoles }), JsonClaimValueTypes.Json));
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(Issuer, Audience, claims, now.AddMinutes(-1), now.AddMinutes(5), credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public HttpClient ClientFor(Guid userId, params string[] realmRoles) => ClientFor(userId, new Dictionary<string, string>(), realmRoles);

    public HttpClient ClientFor(Guid userId, IReadOnlyDictionary<string, string> extraClaims, params string[] realmRoles)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", CreateToken(userId, extraClaims, realmRoles));
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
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
            RemoveAll<HybridCache>(services);
            var cache = new ServiceCollection();
            cache.AddFusionCache().AsHybridCache();
            services.AddSingleton(cache.BuildServiceProvider().GetRequiredService<HybridCache>());
            RemoveAll<TimeProvider>(services);
            services.AddSingleton<TimeProvider>(Clock);

            var contextRegistrations = new[]
            {
                typeof(AccessDbContext), typeof(DbContextOptions<AccessDbContext>), typeof(IDbContextOptionsConfiguration<AccessDbContext>)
            };
            foreach (var registration in services.Where(service => contextRegistrations.Contains(service.ServiceType)).ToArray())
                services.Remove(registration);
            services.AddDbContext<AccessDbContext>(options => options
                .UseNpgsql(database.ConnectionString, postgres => postgres.MigrationsHistoryTable("__ef_migrations_history", "ef"))
                .UseSnakeCaseNamingConvention());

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
                    IssuerSigningKey = new RsaSecurityKey(signingKey.ExportParameters(false)) { KeyId = "access-test-key" },
                    ClockSkew = TimeSpan.Zero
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
}

/// <summary>A clock the tests set.</summary>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
