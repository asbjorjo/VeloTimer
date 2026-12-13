using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

public sealed class ActivitySummaryTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Facility = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherFacility = Guid.Parse("10000000-0000-0000-0000-000000000002");

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Activity_CountsPublicSessionsRidersDistanceAndRidersOnTrack()
    {
        var ada = Profile("Ada");
        var bo = Profile("Bo");
        var hidden = Profile("Hidden", isPublic: false);
        await Seed([ada, bo, hidden],
            Session(ada, Now.AddHours(-3), Now.AddHours(-2), 20_000),
            Session(ada, Now.AddMinutes(-30), Now.AddMinutes(-1), 8_000),
            Session(bo, Now.AddHours(-1), Now.AddMinutes(-10), 5_000),
            Session(hidden, Now.AddMinutes(-20), Now, 4_000),
            Session(null, Now.AddMinutes(-20), Now, 4_000),
            Session(bo, Now.AddDays(-2), Now.AddDays(-2).AddHours(1), 9_000),
            Session(bo, Now.AddMinutes(-5), Now, 1_000, OtherFacility));

        var today = await Get($"from={Escape(Now.AddHours(-12))}&facilityId={Facility}");
        Assert.Equal(3, today.Sessions);
        Assert.Equal(2, today.Riders);
        Assert.Equal(1, today.ActiveNow);
        Assert.Equal(33_000, today.DistanceMetres, 6);
        Assert.Equal(TimeSpan.FromMinutes(2), today.ActiveWindow);
        Assert.Equal(Now, today.AsOfUtc);

        var everywhere = await Get($"from={Escape(Now.AddHours(-12))}");
        Assert.Equal(4, everywhere.Sessions);
        Assert.Equal(2, everywhere.ActiveNow);
    }

    [Fact]
    public async Task Activity_WithASportCountsOnlySessionsInIt()
    {
        var ada = Profile("Ada");
        var skate = Session(ada, Now.AddHours(-1), Now.AddMinutes(-30), 6_000, OtherFacility);
        skate.SportType = VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating;
        await Seed([ada], Session(ada, Now.AddHours(-3), Now.AddHours(-2), 20_000), skate);

        var from = Escape(Now.AddHours(-12));
        Assert.Equal(2, (await Get($"from={from}")).Sessions);
        Assert.Equal(20_000, (await Get($"from={from}&sport=TrackCycling")).DistanceMetres, 6);
        Assert.Equal(6_000, (await Get($"from={from}&sport=LongTrackSkating")).DistanceMetres, 6);
        // A facility's own count ignores the sport.
        Assert.Equal(1, (await Get($"from={from}&facilityId={OtherFacility}&sport=TrackCycling")).Sessions);
        using var client = Client();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/statistics/activity?from={from}&sport=Curling")).StatusCode);
    }

    [Fact]
    public async Task Activity_IncludesSessionsOverlappingTheRangeEdges()
    {
        var ada = Profile("Ada");
        await Seed([ada], Session(ada, Now.AddHours(-13), Now.AddHours(-11), 1_000), Session(ada, Now.AddHours(-14), Now.AddHours(-12).AddTicks(-1), 1_000));
        var summary = await Get($"from={Escape(Now.AddHours(-12))}&to={Escape(Now)}");
        Assert.Equal(1, summary.Sessions);
        Assert.Equal(0, summary.ActiveNow);
    }

    [Theory]
    [InlineData("")]
    [InlineData("from=2026-11-29T12:00:00Z&to=2026-11-29T11:00:00Z")]
    [InlineData("from=2026-10-01T00:00:00Z&to=2026-11-29T00:00:00Z")]
    [InlineData("from=2026-11-29T00:00:00Z&facilityId=00000000-0000-0000-0000-000000000000")]
    public async Task Activity_RejectsMissingOrInvalidRanges(string query)
    {
        using var client = Client();
        var response = await client.GetAsync("/api/statistics/activity?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static string Escape(DateTimeOffset value) => Uri.EscapeDataString(value.ToString("O"));

    private HttpClient Client()
    {
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(new FixedTime(Now)))).CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        return client;
    }

    private async Task<ActivitySummaryDTO> Get(string query)
    {
        using var client = Client();
        var response = await client.GetAsync("/api/statistics/activity?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ActivitySummaryDTO>())!;
    }

    private static StatsProfile Profile(string name, bool isPublic = true) =>
        new() { UserId = Guid.NewGuid(), ProfileName = name, IsPublic = isPublic };

    private static RidingSession Session(StatsProfile? profile, DateTimeOffset start, DateTimeOffset end, double metres, Guid? facility = null) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = facility ?? Facility,
        StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(),
        TimeStart = start.UtcDateTime, TimeEnd = end.UtcDateTime, DistanceMetres = metres, PassingCount = 10,
        StatsProfileUserId = profile?.UserId
    };

    private async Task Seed(StatsProfile[] profiles, params RidingSession[] sessions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(profiles);
        storage.AddRange(sessions);
        await storage.SaveChangesAsync();
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
