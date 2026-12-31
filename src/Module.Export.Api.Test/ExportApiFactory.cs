using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using VeloTime.Module.Export.Service;
using VeloTime.Module.Export.Storage;
using VeloTime.Module.Export.Strava;

namespace VeloTime.Module.Export.Api.Test;

/// <summary>The Export API over a test database, with a scripted Strava and a fake clock. The upload worker does
/// not run on its own: tests call <see cref="RunWorkerAsync"/>.</summary>
public sealed class ExportApiFactory(PostgresFixture database) : WebApplicationFactory<Program>
{
    private readonly RSA signingKey = RSA.Create(2048);
    public const string Issuer = "https://issuer.example/realm";
    public const string Audience = "https://build.invalid";
    public FakeStrava Strava { get; } = new();
    public TestClock Time { get; } = new(new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero));

    public HttpClient Rider(Guid userId)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var credentials = new SigningCredentials(new RsaSecurityKey(signingKey) { KeyId = "export-test-key" }, SecurityAlgorithms.RsaSha256);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(Issuer, Audience, [new Claim("sub", userId.ToString("D"))], now.AddMinutes(-1), now.AddMinutes(5), credentials);
        client.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }

    /// <summary>Sessions as Statistics would return them to the Export service client.</summary>
    public FakeSessions Sessions { get; } = new();

    /// <summary>Notices auto-export sent to riders.</summary>
    public FakeNotices Notices { get; } = new();

    public HttpClient Anonymous() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    public async Task<bool> RunWorkerAsync() => await Worker().RunOnceAsync(CancellationToken.None);

    /// <summary>Delivers a session event to the auto-export handler, as the bus would.</summary>
    public async Task HandleAsync(VeloTime.Module.Statistics.Interface.Messages.RidingSessionChangedV1 message)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RidingSessionChangedHandler>().OnHandle(message, CancellationToken.None);
    }

    /// <summary>Looks at the next due session once.</summary>
    public Task<bool> RunAutoExportAsync() => new AutoExportWorker(Services.GetRequiredService<IServiceScopeFactory>(),
        Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AutoExportOptions>>(), Time,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<AutoExportWorker>.Instance).RunOnceAsync(CancellationToken.None);

    /// <summary>Shares a replica's Strava pause through the database; the app's own when none is given.</summary>
    public Task ShareRateLimitAsync(StravaRateLimit? replica = null) => Worker(replica).ShareRateLimitAsync(CancellationToken.None);

    private ExportUploadWorker Worker(StravaRateLimit? rateLimit = null) =>
        new(Services.GetRequiredService<IServiceScopeFactory>(), rateLimit ?? Services.GetRequiredService<StravaRateLimit>(),
            Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ExportUploadWorker>.Instance);

    /// <summary>Runs the push subscription check once, with the given settings on top of the app's.</summary>
    public Task<StravaSubscriptionOutcome> EnsureSubscriptionAsync(Action<StravaOptions> configure)
    {
        var settings = Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<StravaOptions>>().Value;
        var copy = new StravaOptions
        {
            ClientId = settings.ClientId, ClientSecret = settings.ClientSecret, RedirectUri = settings.RedirectUri,
            WebhookVerifyToken = settings.WebhookVerifyToken, ApiBase = settings.ApiBase,
        };
        configure(copy);
        return new StravaSubscriptionWorker(Services.GetRequiredService<IServiceScopeFactory>(), Microsoft.Extensions.Options.Options.Create(copy),
            Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<StravaSubscriptionWorker>.Instance).EnsureAsync(CancellationToken.None);
    }

    public ExportDbContext Db() => database.CreateContext();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OIDC_AUDIENCE"] = Audience,
            ["ConnectionStrings:keycloak"] = Issuer,
            ["ConnectionStrings:velotimedb"] = database.ConnectionString,
            ["Export:Strava:ClientId"] = "12345",
            ["Export:Strava:ClientSecret"] = "client-secret",
            ["Export:Strava:RedirectUri"] = "https://velotime.example/export/strava/callback",
            ["Export:Strava:WebhookVerifyToken"] = "verify-me",
            ["Export:KeyRingKey"] = Convert.ToBase64String(Enumerable.Range(1, 32).Select(b => (byte)b).ToArray()),
            ["Export:Strava:ApiBase"] = "https://strava.test/",
        }));
        builder.ConfigureTestServices(services =>
        {
            foreach (var hosted in services.Where(s => s.ImplementationType == typeof(ExportUploadWorker)
                         || s.ImplementationType == typeof(StravaSubscriptionWorker)
                         || s.ImplementationType == typeof(AutoExportWorker)).ToArray()) services.Remove(hosted);
            // No bus in tests: the auto-export pieces the bus registration would add, over scripted sessions.
            services.PostConfigure<AutoExportOptions>(o => o.Available = true);
            services.AddScoped<RidingSessionChangedHandler>();
            services.AddSingleton<IExportSessionSource>(Sessions);
            services.AddSingleton<IExportNoticeSender>(Notices);
            services.AddSingleton<TimeProvider>(Time);
            services.AddHttpClient<StravaClient>().ConfigurePrimaryHttpMessageHandler(() => Strava).SetHandlerLifetime(Timeout.InfiniteTimeSpan);

            var contextRegistrations = new[]
            {
                typeof(ExportDbContext), typeof(DbContextOptions<ExportDbContext>), typeof(IDbContextOptionsConfiguration<ExportDbContext>)
            };
            foreach (var registration in services.Where(s => contextRegistrations.Contains(s.ServiceType)).ToArray()) services.Remove(registration);
            services.AddDbContext<ExportDbContext>(options => options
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
                    ValidateIssuer = true, ValidIssuer = Issuer, ValidateAudience = true, ValidAudience = Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new RsaSecurityKey(signingKey.ExportParameters(false)) { KeyId = "export-test-key" },
                    ValidateLifetime = true, ClockSkew = TimeSpan.Zero
                };
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) signingKey.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Strava as scripted responses, recording every request.</summary>
public sealed class FakeStrava : HttpMessageHandler
{
    public List<(HttpMethod Method, string Path, string Body, string? Bearer)> Requests { get; } = [];
    public Queue<Func<HttpRequestMessage, HttpResponseMessage>> Responses { get; } = new();

    public void Reply(HttpStatusCode status, string json, params (string Name, string Value)[] headers) => Responses.Enqueue(_ =>
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    });

    public static string Token(string access, string refresh, DateTimeOffset expires, long? athlete = null) =>
        $$"""{"token_type":"Bearer","access_token":"{{access}}","refresh_token":"{{refresh}}","expires_at":{{expires.ToUnixTimeSeconds()}}{{(athlete is { } id ? $",\"athlete\":{{\"id\":{id}}}" : "")}}}""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Requests) Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body, request.Headers.Authorization?.Parameter));
        Func<HttpRequestMessage, HttpResponseMessage>? respond;
        lock (Responses) Responses.TryDequeue(out respond);
        if (respond is null) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        var response = respond(request);
        response.RequestMessage = request;
        return response;
    }
}

/// <summary>Sessions by id; a missing one reads as gone, and <see cref="Failure"/> throws on every read.</summary>
public sealed class FakeSessions : IExportSessionSource
{
    public Dictionary<Guid, ExportSessionData> Sessions { get; } = [];
    public Exception? Failure { get; set; }
    /// <summary>The conditions read fails: throws, or on the last attempt reads as unread.</summary>
    public bool ConditionsDown { get; set; }
    public int Reads { get; private set; }

    public Task<ExportSessionData?> GetAsync(Guid riderId, Guid sessionId, bool lastAttempt, CancellationToken cancellationToken)
    {
        Reads++;
        if (Failure is not null) throw Failure;
        if (ConditionsDown && !lastAttempt) throw new HttpRequestException("conditions down");
        return Task.FromResult(Sessions.TryGetValue(sessionId, out var data) && data.Detail.Session.Id == sessionId
            ? ConditionsDown ? data with { Conditions = null, ConditionsUnread = true } : data : null);
    }
}

/// <summary>Records notices; <see cref="Failure"/> throws on every send.</summary>
public sealed class FakeNotices : IExportNoticeSender
{
    public List<(Guid NoticeId, Guid UserId, string Provider)> Sent { get; } = [];
    public Exception? Failure { get; set; }

    public Task SendReconnectNeededAsync(Guid noticeId, Guid userId, string provider, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (Failure is not null) throw Failure;
        Sent.Add((noticeId, userId, provider));
        return Task.CompletedTask;
    }
}

/// <summary>A clock the tests move by hand.</summary>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}
