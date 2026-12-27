using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Challenges.Storage;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.TestSupport;

namespace VeloTime.Module.Challenges.Api.Test;

/// <summary>
/// The Challenges API over a test database, with scripted Facilities and Statistics and a clock the test moves. The worker
/// does not run on its own: tests call <see cref="RefreshAsync"/>.
/// </summary>
public sealed class ChallengesApiFactory(PostgresFixture database) : WebApplicationFactory<Program>
{
    private const string Issuer = "https://issuer.example/realm";
    private const string Audience = "https://build.invalid";
    private readonly RSA signingKey = RSA.Create(2048);

    public TestClock Time { get; } = new(new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero));
    public FakeFacilities Facilities { get; } = new();
    public FakeStatistics Statistics { get; } = new();
    public FakeNotices Notices { get; } = new();

    public IChallengesClient Platform() => Admin(new Claim(LegacyTestAccess.PermissionClaimType, LegacyTestAccess.GlobalPermission));

    public IChallengesClient FacilityAdmin(params Guid[] facilities) =>
        Admin(facilities.Select(id => LegacyTestAccess.FacilityGrant(AccessPermissions.ChallengesManage, id)).ToArray());

    /// <summary>A signed-in rider, and a coach of the riders in <paramref name="coached"/>.</summary>
    public IChallengesClient Rider(Guid id, params Guid[] coached) =>
        Client(id, coached.Select(rider => new Claim(AccessClaims.ClaimType, $"{AccessPermissions.RiderView}|{AccessObjectTypes.Rider}|{rider:D}")).ToArray());

    public IChallengesClient Admin(params Claim[] claims) => Client(Guid.NewGuid(), claims);

    public IChallengesClient Client(Guid subject, params Claim[] claims)
    {
        var http = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var credentials = new SigningCredentials(new RsaSecurityKey(signingKey) { KeyId = "challenges-test-key" }, SecurityAlgorithms.RsaSha256);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(Issuer, Audience, [new("sub", subject.ToString("D")), new("preferred_username", "tester"), .. claims],
            now.AddMinutes(-1), now.AddMinutes(5), credentials);
        http.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return new ChallengesClient(http);
    }

    /// <summary>One turn of a worker, as one replica would take it.</summary>
    public async Task<bool> RefreshAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChallengeRefresher>().RunOnceAsync(CancellationToken.None);
    }

    /// <summary>Sends the due trophy notices, one at a time, and returns how many turns it took.</summary>
    public async Task<int> SendNoticesAsync()
    {
        for (var turns = 0; ; turns++)
        {
            await using var scope = Services.CreateAsyncScope();
            if (!await scope.ServiceProvider.GetRequiredService<TrophyNotices>().SendOneAsync(CancellationToken.None)) return turns;
        }
    }

    public ChallengesDbContext Db() => database.CreateContext();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        // UseSetting, not ConfigureAppConfiguration: AddModuleIdentity reads the connection while the host is being built.
        builder.UseSetting("OIDC_AUDIENCE", Audience);
        builder.UseSetting("ConnectionStrings:keycloak", Issuer);
        builder.UseSetting("ConnectionStrings:velotimedb", database.ConnectionString);
        builder.ConfigureTestServices(services =>
        {
            foreach (var worker in services.Where(s => s.ImplementationType == typeof(ChallengeWorker)).ToArray()) services.Remove(worker);
            services.UseLegacyTestAccess();
            services.AddSingleton<TimeProvider>(Time);
            services.AddSingleton<IChallengeFacilitySource>(Facilities);
            services.AddSingleton<IChallengeScoreSource>(Statistics);
            services.AddSingleton<ITrophyNoticeSender>(Notices);
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Authority = null;
                options.MetadataAddress = string.Empty;
                options.ConfigurationManager = null;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = Issuer, ValidAudience = Audience, ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new RsaSecurityKey(signingKey.ExportParameters(false)) { KeyId = "challenges-test-key" }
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

public sealed class FakeFacilities : IChallengeFacilitySource
{
    public static readonly FacilityInfo Oslo = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Oslo", SportType.TrackCycling, true);
    public static readonly FacilityInfo Bergen = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Bergen", SportType.TrackCycling, true);
    public static readonly FacilityInfo Unsubscribed = new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Old track", SportType.TrackCycling, false);
    public static readonly FacilityInfo Rink = new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Rink", SportType.LongTrackSkating, true);

    public List<FacilityInfo> All { get; set; } = [Oslo, Bergen, Unsubscribed, Rink];
    public bool Fails { get; set; }

    public async Task<IReadOnlyCollection<Guid>> PublishedAsync(CancellationToken cancellationToken) =>
        (await ListAsync(cancellationToken)).Where(f => f.IsPublished).Select(f => f.Id).ToHashSet();

    public Task<IReadOnlyList<FacilityInfo>> ListAsync(CancellationToken cancellationToken) => Fails
        ? throw new ChallengeSourceException(ChallengeProblems.FacilitiesUnavailable, new HttpRequestException())
        : Task.FromResult<IReadOnlyList<FacilityInfo>>(All);
}

public sealed class FakeNotices : ITrophyNoticeSender
{
    public bool Fails { get; set; }
    /// <summary>What a send waits for, to act as an API that does not answer.</summary>
    public Task Until { get; set; } = Task.CompletedTask;
    public List<TrophyNotice> Sent { get; } = [];

    public async Task SendAsync(TrophyNotice notice, CancellationToken cancellationToken)
    {
        await Until.WaitAsync(cancellationToken);
        if (Fails) throw new HttpRequestException();
        lock (Sent) Sent.Add(notice);
    }
}

public sealed class FakeStatistics : IChallengeScoreSource
{
    public static readonly Guid Item = Guid.Parse("55555555-5555-5555-5555-555555555555");

    public List<RiderScore> Riders { get; set; } = [];
    public Dictionary<Guid, RiderName> Names { get; } = [];
    public bool RecomputePending { get; set; }
    public string? Problem { get; set; }
    /// <summary>Runs while the scores are being read, to change something in between.</summary>
    public Func<Task>? DuringRead { get; set; }
    public List<ScoreQuery> Queries { get; } = [];

    public Guid Rider(string name, double score, bool isPublic = true, Guid? id = null)
    {
        var rider = id ?? Guid.NewGuid();
        Names[rider] = new(name, isPublic);
        Riders.RemoveAll(r => r.UserId == rider);
        Riders.Add(new(rider, score, (long)score, score * 250, null, isPublic));
        return rider;
    }

    public async Task<ScoreReading> ReadAsync(ScoreQuery query, CancellationToken cancellationToken)
    {
        lock (Queries) Queries.Add(query);
        if (Problem is { } problem) throw new ChallengeSourceException(problem, new HttpRequestException());
        var answer = new ScoreReading("Lap", RecomputePending,
            Riders.Where(r => query.RiderIds?.Contains(r.UserId) ?? r.IsPublic).ToList());
        if (DuringRead is { } action) await action();
        return answer;
    }

    public Task<IReadOnlyDictionary<Guid, RiderName>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Problem is null
            ? Task.FromResult<IReadOnlyDictionary<Guid, RiderName>>(Names.Where(n => userIds.Contains(n.Key)).ToDictionary())
            : throw new ChallengeSourceException(Problem, new HttpRequestException());

    public Task<string?> ItemNameAsync(Guid statisticsItemId, CancellationToken cancellationToken) =>
        Task.FromResult(statisticsItemId == Item ? "Flying 200 m" : null);
}

/// <summary>A clock the tests move by hand.</summary>
public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}
