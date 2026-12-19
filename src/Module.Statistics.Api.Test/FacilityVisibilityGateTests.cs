using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Phase 2 of docs/facility-subscription-plan.md: Statistics reads show only facilities with Website in effect, except
/// to platform admins. Ingestion is not covered here; it never checks visibility.
/// </summary>
public sealed class FacilityVisibilityGateTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Rider = Guid.Parse("5b8a3f0e-1c2d-4e5f-8a9b-0c1d2e3f4a5b");
    private readonly Guid open = Guid.NewGuid();
    private readonly Guid closed = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        factory.Visibility.Reset();
        await factory.InitializeDatabaseAsync();
        factory.Visibility.Hide(closed);
    }

    public Task DisposeAsync()
    {
        factory.Visibility.Reset();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task BestResults_LeaveOutHiddenFacilitiesExceptForPlatformAdmins()
    {
        var item = Item("Lap");
        var hiddenWinner = Entry(item, 10, closed);
        var visibleWinner = Entry(item, 20, open);
        await Seed(hiddenWinner, visibleWinner);

        Assert.Equal(visibleWinner.Id, Assert.Single(await Best(Anonymous(), "")).Id);
        await AssertInactive(Anonymous(), $"/api/statistics/best-results?facilityId={closed}");
        Assert.Equal(hiddenWinner.Id, Assert.Single(await Best(Admin(), "")).Id);
        Assert.Equal(hiddenWinner.Id, Assert.Single(await Best(Admin(), $"facilityId={closed}")).Id);
    }

    [Fact]
    public async Task BestResults_HideAFacilityOnceItsWebsiteEndDatePasses()
    {
        var item = Item("Lap");
        var entry = Entry(item, 10, open);
        await Seed(entry);
        factory.Visibility.WebsiteUntil[open] = DateTimeOffset.UtcNow.AddHours(1);
        Assert.Single(await Best(Anonymous(), $"facilityId={open}"));

        factory.Visibility.WebsiteUntil[open] = DateTimeOffset.UtcNow.AddSeconds(-1);
        await AssertInactive(Anonymous(), $"/api/statistics/best-results?facilityId={open}");
        Assert.Empty(await Best(Anonymous(), ""));
    }

    [Fact]
    public async Task Reads_FailClosedWhenFacilityVisibilityCannotBeRead()
    {
        await Seed(Entry(Item("Lap"), 10, open));
        factory.Visibility.Failure = new HttpRequestException("Facilities is down");

        Assert.Empty(await Best(Anonymous(), ""));
        Assert.Single(await Best(Admin(), ""));
    }

    [Fact]
    public async Task Activity_CountsOnlyVisibleFacilities()
    {
        await Seed(Session(open, Now.AddHours(-1)), Session(closed, Now.AddHours(-1)), new StatsProfile { UserId = Rider, ProfileName = "Rider", IsPublic = true });
        var range = $"from={Uri.EscapeDataString(Now.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(Now.ToString("O"))}";

        using var anonymous = Anonymous();
        Assert.Equal(1, (await anonymous.GetFromJsonAsync<ActivitySummaryDTO>($"/api/statistics/activity?{range}"))!.Sessions);
        await AssertInactive(Anonymous(), $"/api/statistics/activity?{range}&facilityId={closed}");
        using var admin = Admin();
        Assert.Equal(2, (await admin.GetFromJsonAsync<ActivitySummaryDTO>($"/api/statistics/activity?{range}"))!.Sessions);
    }

    [Fact]
    public async Task PublicFacilityRoutes_AnswerPaymentRequiredForHiddenFacilities()
    {
        var item = Item("Lap");
        var hidden = Entry(item, 10, closed);
        await Seed(hidden, Entry(item, 12, open));

        using var anonymous = Anonymous();
        await AssertInactive(Anonymous(), $"/api/statistics/public/facilities/{closed}/latest?itemId={item.Id}");
        await AssertInactive(Anonymous(), $"/api/statistics/public/facilities/{closed}/leaderboard?itemId={item.Id}");
        await AssertInactive(Anonymous(), $"/api/statistics/public/facilities/{closed}/lap-totals");
        Assert.Single((await anonymous.GetFromJsonAsync<PublicLatestEntriesDTO>($"/api/statistics/public/facilities/{open}/latest?itemId={item.Id}"))!.Entries);

        using var admin = Admin();
        Assert.Equal(hidden.Id, Assert.Single((await admin.GetFromJsonAsync<PublicLatestEntriesDTO>(
            $"/api/statistics/public/facilities/{closed}/latest?itemId={item.Id}"))!.Entries).Id);
    }

    [Fact]
    public async Task HallOfFame_AllFacilityBoardFollowsVisibilityChanges()
    {
        var item = Item("Lap");
        await Seed(Entry(item, 10, closed, "Hidden rider"), Entry(item, 12, open, "Visible rider"));

        using var anonymous = Anonymous();
        var board = await anonymous.GetFromJsonAsync<HallOfFameDTO>("/api/statistics/hall-of-fame?category=lap");
        Assert.Equal(["Visible rider"], board!.Times.Select(row => row.ProfileName));
        await AssertInactive(Anonymous(), $"/api/statistics/hall-of-fame?category=lap&facilityId={closed}");

        // Switching the facility on shows its results at once: the cached board is keyed by the visibility.
        factory.Visibility.Reset();
        board = await anonymous.GetFromJsonAsync<HallOfFameDTO>("/api/statistics/hall-of-fame?category=lap");
        Assert.Equal(["Hidden rider", "Visible rider"], board!.Times.Select(row => row.ProfileName));
    }

    [Fact]
    public async Task RiderSessions_AtHiddenFacilitiesAreLeftOutOfListsAndPaymentRequiredById()
    {
        var visible = Session(open, Now.AddHours(-3));
        var hidden = Session(closed, Now.AddHours(-1));
        await Seed(visible, hidden);

        using var rider = RiderClient();
        var page = (await rider.GetFromJsonAsync<RiderSessionsPageDTO>("/api/statistics/me/sessions"))!;
        Assert.Equal([visible.Id], page.Sessions.Select(session => session.Id));
        await AssertInactive(RiderClient(), $"/api/statistics/me/sessions/{hidden.Id}");
        await AssertInactive(RiderClient(), $"/api/statistics/me/sessions/{hidden.Id}/samples");
        await AssertInactive(RiderClient(), $"/api/statistics/me/sessions/{hidden.Id}/sets");
        await AssertInactive(RiderClient(), $"/api/statistics/me/sessions/{hidden.Id}/entries");
        await AssertInactive(RiderClient(), $"/api/statistics/me/sessions?facilityId={closed}");
        Assert.Equal(HttpStatusCode.NotFound, (await rider.GetAsync($"/api/statistics/me/sessions/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rider.GetAsync($"/api/statistics/me/sessions/{visible.Id}")).StatusCode);

        // Back on reactivation, with nothing recomputed.
        factory.Visibility.Reset();
        Assert.Equal(HttpStatusCode.OK, (await rider.GetAsync($"/api/statistics/me/sessions/{hidden.Id}")).StatusCode);
    }

    [Fact]
    public async Task LiveSession_AtAHiddenFacilityIsPaymentRequired()
    {
        var now = DateTime.UtcNow;
        await Seed(Session(closed, now.AddMinutes(-5), now.AddSeconds(-10)));

        using var rider = RiderClient();
        await AssertInactive(RiderClient(), "/api/statistics/me/live/session");

        factory.Visibility.Reset();
        Assert.Equal(HttpStatusCode.OK, (await rider.GetAsync("/api/statistics/me/live/session")).StatusCode);
    }

    [Fact]
    public void Scope_FingerprintChangesWithTheVisibleSet()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.Equal(FacilityScope.Of([first, second]).Fingerprint, FacilityScope.Of([second, first, first]).Fingerprint);
        Assert.NotEqual(FacilityScope.Of([first]).Fingerprint, FacilityScope.Of([first, second]).Fingerprint);
        Assert.NotEqual(FacilityScope.All.Fingerprint, FacilityScope.Of([]).Fingerprint);
        Assert.True(FacilityScope.All.Allows(first));
        Assert.False(FacilityScope.Of([second]).Allows(first));
    }

    /// <summary>402 with the inactive problem code, never 404 (owner decision 2026-12-01).</summary>
    private static async Task AssertInactive(HttpClient client, string path)
    {
        using (client)
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.Equal(FacilityInactive.Code, problem.GetProperty("code").GetString());
        }
    }

    private HttpClient Anonymous()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        return client;
    }

    private HttpClient Admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add("X-Test-Role", "velotime.admin");
        return client;
    }

    private HttpClient RiderClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Rider.ToString());
        return client;
    }

    private static async Task<List<BestStatisticsResultDTO>> Best(HttpClient client, string query)
    {
        using (client)
            return (await client.GetFromJsonAsync<List<BestStatisticsResultDTO>>("/api/statistics/best-results?" + query))!;
    }

    private async Task Seed(params object[] rows)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(rows);
        await storage.SaveChangesAsync();
    }

    /// <summary>"Lap" is the lap item: its distance comes from the layout and its laps record 250 m snapshots.</summary>
    private static StatisticsItem Item(string name) => name == "Lap"
        ? new() { Id = Guid.NewGuid(), Name = name, Distance = 0, DistanceMode = StatisticsDistanceMode.CourseLayout }
        : new() { Id = Guid.NewGuid(), Name = name, Distance = 250 };

    private static StatisticsEntry Entry(StatisticsItem item, double seconds, Guid facility, string rider = "Public rider") => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = item,
        StatisticsItemConfig = new SimpleStatisticsItemConfig
        {
            // The item named Lap runs from the layout's lap line to itself, which makes it the facility's lap.
            Id = Guid.NewGuid(), StatisticsItem = item,
            CoursePointStart = item.Name == "Lap" ? TestFacilityCourses.LapLine : Guid.NewGuid(),
            CoursePointEnd = item.Name == "Lap" ? TestFacilityCourses.LapLine : Guid.NewGuid()
        },
        StatsProfile = new StatsProfile { UserId = Guid.NewGuid(), ProfileName = rider, IsPublic = true },
        TransponderId = Guid.NewGuid(), Facility = new() { Id = facility }, IsValid = true,
        TimeStart = Now.AddSeconds(-seconds), TimeEnd = Now,
        Duration = TimeSpan.FromSeconds(seconds), Speed = 250 / seconds, DistanceMetres = 250
    };

    private static RidingSession Session(Guid facility, DateTime start, DateTime? end = null) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = facility, StartPassingId = Guid.NewGuid(),
        EndPassingId = Guid.NewGuid(), TimeStart = start, TimeEnd = end ?? start.AddMinutes(40), PassingCount = 10, SampleCount = 9,
        DistanceMetres = 1000, MovingTime = TimeSpan.FromMinutes(2), MaxSpeed = 16.5, ValidEntryCount = 1,
        StatsProfileUserId = Rider
    };
}
