using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.TestSupport;

namespace VeloTime.Module.Challenges.Api.Test;

/// <summary>What an info screen shows of a challenge.</summary>
public sealed class ScreenChallengesTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2027, 1, 11, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddDays(7);
    private static readonly Guid Oslo = FakeFacilities.Oslo.Id;
    private readonly ChallengesApiFactory app = new(database);
    private ChallengesClient Screen => new(app.CreateClient());

    public Task InitializeAsync() => string.IsNullOrEmpty(database.ConnectionString) ? Task.CompletedTask : database.ResetAsync();
    public async Task DisposeAsync() => await app.DisposeAsync();

    [PostgresFact]
    public async Task Screen_FollowsTheChallengeWithoutAToken_AndKeepsTheWinners()
    {
        var id = await PublishedAsync(ChallengesApiTests.Draft());
        app.Statistics.Rider("Anne", 260);
        app.Statistics.Rider("Bo", 510);
        app.Statistics.Rider("Cato", 40);

        var upcoming = await Screen.GetScreenChallengeAsync(Oslo, id, 2, null);
        Assert.Equal((ChallengeState.Upcoming, "Christmas laps", "Julerunder", 0, 0), (upcoming.State, upcoming.EnglishName, upcoming.NorwegianName, upcoming.RiderCount, upcoming.Rows.Count));

        app.Time.Now = Start.AddDays(1);
        await app.RefreshAsync();
        var running = await Screen.GetScreenChallengeAsync(Oslo, id, 2, null);
        Assert.Equal((ChallengeState.Running, 3), (running.State, running.RiderCount));
        Assert.Equal([(100d, 2), (250d, 2), (500d, 1)], running.Goals.Select(g => (g.Target, g.ReachedCount)));
        Assert.Equal([(1, "Bo", 510d, 3), (2, "Anne", 260d, 2)], running.Rows.Select(r => (r.Rank, r.RiderName, r.Score, r.GoalLevel)));

        app.Time.Now = End.AddHours(48);
        await app.RefreshAsync();
        var admin = app.Platform();
        await admin.ArchiveChallengeAsync(id, new((await admin.GetChallengeAsync(id)).Version));
        var final = await Screen.GetScreenChallengeAsync(Oslo, id, 48, null);
        Assert.Equal((ChallengeState.Final, "Bo", 3), (final.State, final.Rows[0].RiderName, final.Rows.Count));
    }

    [PostgresFact]
    public async Task RidersWhoJoined_AreCountedBeforeTheyRide_AndPrivateOnesOnlyCounted()
    {
        var id = await PublishedAsync(ChallengesApiTests.Draft() with { Enrolment = ChallengeEnrolment.Join });
        await app.Rider(app.Statistics.Rider("Anne", 260)).JoinChallengeAsync(id);
        Assert.Equal(1, (await Screen.GetScreenChallengeAsync(Oslo, id, 10, null)).RiderCount);

        await app.Rider(app.Statistics.Rider("Hidden", 900, isPublic: false)).JoinChallengeAsync(id);
        app.Time.Now = Start.AddDays(1);
        await app.RefreshAsync();
        var running = await Screen.GetScreenChallengeAsync(Oslo, id, 10, null);
        Assert.Equal((2, 2, "Anne"), (running.RiderCount, running.Goals[0].ReachedCount, Assert.Single(running.Rows).RiderName));
    }

    [PostgresFact]
    public async Task Screens_GetOnlyPublishedChallengesThatCountTheirFacility()
    {
        var admin = app.Platform();
        var draft = (await admin.CreateChallengeAsync(ChallengesApiTests.Draft())).Id;
        var oslo = await PublishedAsync(ChallengesApiTests.Draft());
        var everywhere = await PublishedAsync(ChallengesApiTests.Draft() with { AllFacilities = true, FacilityIds = [] });
        Assert.Equal(everywhere, (await Screen.GetScreenChallengeAsync(FakeFacilities.Bergen.Id, everywhere, 10, null)).Id);
        await FailsAsync(404, () => Screen.GetScreenChallengeAsync(FakeFacilities.Bergen.Id, oslo, 10, null));
        await FailsAsync(404, () => Screen.GetScreenChallengeAsync(Oslo, draft, 10, null));
        await FailsAsync(404, () => Screen.GetScreenChallengeAsync(Oslo, Guid.NewGuid(), 10, null));
        await admin.CancelChallengeAsync(oslo, new((await admin.GetChallengeAsync(oslo)).Version));
        await FailsAsync(404, () => Screen.GetScreenChallengeAsync(Oslo, oslo, 10, null));
        await FailsAsync(400, () => Screen.GetScreenChallengeAsync(Oslo, everywhere, 0, null));
        await FailsAsync(400, () => Screen.GetScreenChallengeAsync(Oslo, everywhere, 49, null));
    }

    private async Task<Guid> PublishedAsync(ChallengeDraftDTO draft)
    {
        var admin = app.Platform();
        var created = await admin.CreateChallengeAsync(draft);
        return (await admin.PublishChallengeAsync(created.Id, new(created.Version))).Id;
    }

    private static async Task FailsAsync(int status, Func<Task> call) =>
        Assert.Equal(status, (await Assert.ThrowsAnyAsync<ApiException>(call)).StatusCode);
}
