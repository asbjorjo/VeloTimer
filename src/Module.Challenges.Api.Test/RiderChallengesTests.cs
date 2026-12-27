using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;
using VeloTime.TestSupport;

namespace VeloTime.Module.Challenges.Api.Test;

/// <summary>What riders and coaches do with challenges.</summary>
public sealed class RiderChallengesTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2027, 1, 11, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddDays(7);
    private static readonly ChallengeDraftDTO Joined = ChallengesApiTests.Draft() with { Enrolment = ChallengeEnrolment.Join };
    private readonly ChallengesApiFactory app = new(database);

    public Task InitializeAsync() => string.IsNullOrEmpty(database.ConnectionString) ? Task.CompletedTask : database.ResetAsync();
    public async Task DisposeAsync() => await app.DisposeAsync();

    [PostgresFact]
    public async Task Rider_JoinsFollowsTheProgressAndKeepsTheTrophies()
    {
        var id = await PublishedAsync(Joined);
        var (anne, bo, cato) = (app.Statistics.Rider("Anne", 260), app.Statistics.Rider("Bo", 300), app.Statistics.Rider("Cato", 400));
        var client = app.Rider(anne);
        Assert.Null(Assert.Single(await client.BrowseChallengesAsync(null)).Progress);
        Assert.Empty(await client.ListOwnChallengesAsync());

        var joined = await client.JoinChallengeAsync(id);
        Assert.Equal((1, app.Time.Now, null), (joined.RiderCount, joined.Progress!.JoinedAt, joined.Progress.Score));
        app.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(joined.Progress.JoinedAt, (await client.JoinChallengeAsync(id)).Progress!.JoinedAt);
        await app.Rider(bo).JoinChallengeAsync(id);

        app.Time.Now = Start.AddDays(1);
        Assert.True(await app.RefreshAsync());
        var mine = Assert.Single(await client.ListOwnChallengesAsync());
        Assert.Equal((ChallengeState.Running, 2), (mine.State, mine.RiderCount));
        Assert.Equal((260d, 2, 2, 1, 300d), (mine.Progress!.Score, mine.Progress.Rank, mine.Progress.GoalLevel, mine.Progress.NextRank, mine.Progress.NextRankScore));
        // Cato rode most and did not join.
        Assert.Null((await app.Rider(cato).GetRiderChallengeAsync(id)).Progress);
        Assert.Equal([(1, "Bo", false), (2, "Anne", true)], (await client.GetChallengeRankingAsync(id)).Rows.Select(r => (r.Rank, r.RiderName, r.IsMe)));

        app.Time.Now = End;
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => app.Rider(cato).JoinChallengeAsync(id));
        app.Time.Now = End.AddHours(48);
        Assert.True(await app.RefreshAsync());
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => client.LeaveChallengeAsync(id));
        Assert.Empty(await client.ListOwnChallengesAsync());
        var final = await client.GetRiderChallengeAsync(id);
        Assert.Equal((ChallengeState.Final, null, 2), (final.State, final.SettlesAt, final.Progress!.Rank));
        Assert.Equal([(ChallengeTrophyKind.Placement, 2, "laps-silver"), (ChallengeTrophyKind.Goal, 2, "laps-goal-2")],
            (await client.ListOwnTrophiesAsync()).Select(t => (t.Kind, t.Level, t.Artwork)));

        // The facility's subscription ends: the challenge is hidden, the trophies stay.
        app.Facilities.All = [FakeFacilities.Oslo with { IsPublished = false }];
        Assert.Empty(await client.BrowseChallengesAsync(null));
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => client.GetRiderChallengeAsync(id));
        Assert.Equal(2, (await client.ListOwnTrophiesAsync()).Count);
    }

    [PostgresFact]
    public async Task LeavingRemovesTheScoreAtOnce_AndRejoiningBringsItBack()
    {
        var id = await PublishedAsync(Joined);
        var (anne, bo) = (app.Statistics.Rider("Anne", 260), app.Statistics.Rider("Bo", 300));
        await app.Rider(anne).JoinChallengeAsync(id);
        await app.Rider(bo).JoinChallengeAsync(id);
        app.Time.Now = Start.AddDays(1);
        await app.RefreshAsync();

        Assert.Null((await app.Rider(bo).LeaveChallengeAsync(id)).Progress);
        Assert.Equal(["Anne"], (await app.Rider(anne).GetChallengeRankingAsync(id)).Rows.Select(r => r.RiderName));
        Assert.Null((await app.Rider(bo).LeaveChallengeAsync(id)).Progress);
        Assert.NotNull((await app.Rider(bo).JoinChallengeAsync(id)).Progress!.JoinedAt);
        app.Time.Advance(TimeSpan.FromMinutes(1));
        await app.RefreshAsync();
        Assert.Equal(["Bo", "Anne"], (await app.Rider(anne).GetChallengeRankingAsync(id)).Rows.Select(r => r.RiderName));
    }

    [PostgresFact]
    public async Task LeavingWhileTheResultIsRead_KeepsTheRiderOutOfIt()
    {
        var id = await PublishedAsync(Joined);
        var (anne, bo) = (app.Statistics.Rider("Anne", 260), app.Statistics.Rider("Bo", 300));
        await app.Rider(anne).JoinChallengeAsync(id);
        await app.Rider(bo).JoinChallengeAsync(id);
        app.Time.Now = End.AddDays(3);
        app.Statistics.DuringRead = () => app.Rider(bo).LeaveChallengeAsync(id);

        Assert.True(await app.RefreshAsync());

        Assert.Equal([(1, "Anne")], (await app.Rider(anne).GetChallengeRankingAsync(id)).Rows.Select(r => (r.Rank, r.RiderName)));
        Assert.Empty(await app.Rider(bo).ListOwnTrophiesAsync());
        Assert.Null((await app.Rider(bo).GetRiderChallengeAsync(id)).Progress);
    }

    [PostgresFact]
    public async Task EveryoneChallenge_NeedsNoJoining_AndPrivateRidersSeeTheirOwnScore()
    {
        var id = await PublishedAsync(ChallengesApiTests.Draft());
        app.Statistics.Rider("Anne", 260);
        var hidden = app.Statistics.Rider("Hidden", 300, isPublic: false);
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => app.Rider(hidden).JoinChallengeAsync(id));
        var other = await PublishedAsync(Joined);
        await app.Rider(hidden).JoinChallengeAsync(other);
        app.Time.Now = Start.AddDays(1);
        while (await app.RefreshAsync()) { }

        var progress = (await app.Rider(hidden).GetRiderChallengeAsync(other)).Progress!;
        Assert.Equal((300d, null, 2, null), (progress.Score, progress.Rank, progress.GoalLevel, progress.NextRank));
        var ranking = await app.Rider(hidden).GetChallengeRankingAsync(other);
        Assert.Equal((0, 1), (ranking.Rows.Count, ranking.PrivateRiderCount));
        Assert.Equal(1, (await app.Rider(hidden).GetRiderChallengeAsync(id)).RiderCount);
    }

    [PostgresFact]
    public async Task Riders_SeeNoDraftsAndOnlyTheFacilityTheyAskFor()
    {
        var admin = app.Platform();
        var draft = await admin.CreateChallengeAsync(Joined);
        var oslo = await PublishedAsync(Joined);
        var bergen = await PublishedAsync(Joined with { FacilityIds = [FakeFacilities.Bergen.Id] });
        var everywhere = await PublishedAsync(Joined with { AllFacilities = true, FacilityIds = [] });
        var rider = app.Rider(Guid.NewGuid());

        Assert.Equal(new[] { oslo, bergen, everywhere }.Order(), (await rider.BrowseChallengesAsync(null)).Select(c => c.Id).Order());
        Assert.Equal(new[] { bergen, everywhere }.Order(), (await rider.BrowseChallengesAsync(FakeFacilities.Bergen.Id)).Select(c => c.Id).Order());
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => rider.GetRiderChallengeAsync(draft.Id));
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => rider.JoinChallengeAsync(draft.Id));

        // Cancelled: out of the list, and still explained to someone with the link.
        var version = (await admin.GetChallengeAsync(oslo)).Version;
        await admin.CancelChallengeAsync(oslo, new(version));
        Assert.DoesNotContain(await rider.BrowseChallengesAsync(null), c => c.Id == oslo);
        Assert.Equal(ChallengeState.Cancelled, (await rider.GetRiderChallengeAsync(oslo)).State);
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => rider.JoinChallengeAsync(oslo));

        app.Facilities.Fails = true;
        await FailsAsync(503, ChallengeErrorCodes.DependencyUnavailable, () => rider.BrowseChallengesAsync(null));
    }

    [PostgresFact]
    public async Task Coaches_SeeTheirRidersOnly()
    {
        var id = await PublishedAsync(Joined);
        var anne = app.Statistics.Rider("Anne", 260);
        await app.Rider(anne).JoinChallengeAsync(id);
        var coach = app.Rider(Guid.NewGuid(), anne);

        Assert.Equal(id, Assert.Single(await coach.ListRiderChallengesAsync(anne)).Id);
        app.Time.Now = End.AddDays(3);
        await app.RefreshAsync();
        Assert.Equal(2, (await coach.ListRiderTrophiesAsync(anne)).Count);
        Assert.Equal(2, (await app.Rider(anne).ListRiderTrophiesAsync(anne)).Count);
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => coach.ListRiderTrophiesAsync(Guid.NewGuid()));
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => app.Platform().ListRiderChallengesAsync(anne));
    }

    [PostgresFact]
    public async Task Winners_GetOneNoticeEach_TriedAgainUntilItIsSent()
    {
        await PublishedAsync(ChallengesApiTests.Draft());
        var (anne, bo) = (app.Statistics.Rider("Anne", 260), app.Statistics.Rider("Bo", 60));
        for (var i = 0; i < 2; i++) app.Statistics.Rider($"Podium {i}", 1000);
        app.Statistics.Rider("Nothing", 5);
        app.Time.Now = End.AddDays(3);
        await app.RefreshAsync();

        app.Notices.Fails = true;
        Assert.True(await app.SendNoticesAsync() > 0);
        app.Notices.Fails = false;
        Assert.Equal(0, await app.SendNoticesAsync());
        app.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(3, await app.SendNoticesAsync());
        app.Time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, await app.SendNoticesAsync());

        Assert.DoesNotContain(app.Notices.Sent, n => n.UserId == bo);
        var notice = Assert.Single(app.Notices.Sent, n => n.UserId == anne);
        Assert.Equal(("You won two trophies", "You took third place and reached goal 2 in the challenge “Christmas laps”. The trophies are on your Trophies page."), notice.English);
        Assert.Equal(("Du har vunnet to trofeer", "Du tok tredjeplassen og nådde mål 2 i utfordringen «Julerunder». Du finner trofeene på siden Trofeer."), notice.Norwegian);
        await using var db = app.Db();
        Assert.Contains(notice.Id, await db.Trophies.Where(t => t.UserId == anne).Select(t => t.Id).ToListAsync());
    }

    [PostgresFact]
    public async Task Standings_KeepUpWhileNotificationsDoesNotAnswer()
    {
        await PublishedAsync(ChallengesApiTests.Draft());
        app.Statistics.Rider("Anne", 260);
        app.Time.Now = End.AddDays(3);
        await app.RefreshAsync();
        var running = await PublishedAsync(ChallengesApiTests.Draft() with { From = End, To = End.AddDays(10) });
        app.Notices.Until = new TaskCompletionSource().Task;

        using var worker = new ChallengeWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Time, NullLogger<ChallengeWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await using var db = app.Db();
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!await db.Scores.AnyAsync(s => s.ChallengeId == running, patience.Token)) await Task.Delay(50, patience.Token);
            Assert.Empty(app.Notices.Sent);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    [PostgresFact]
    public async Task Notices_AreNotSentForWithdrawnTrophiesOrOldNews()
    {
        var id = await PublishedAsync(ChallengesApiTests.Draft() with { PlacementTrophies = false });
        var (anne, _) = (app.Statistics.Rider("Anne", 260), app.Statistics.Rider("Bo", 260));
        app.Time.Now = End.AddDays(3);
        await app.RefreshAsync();
        var trophy = (await app.Platform().ListChallengeTrophiesAsync(id)).Single(t => t.RiderId == anne);
        await app.Platform().WithdrawChallengeTrophyAsync(id, trophy.Id, new("A mistake"));
        Assert.Empty(await app.Rider(anne).ListOwnTrophiesAsync());

        app.Notices.Fails = true;
        await app.SendNoticesAsync();
        app.Notices.Fails = false;
        app.Time.Advance(TimeSpan.FromDays(8));
        await app.SendNoticesAsync();

        Assert.Empty(app.Notices.Sent);
        await using var db = app.Db();
        Assert.False(await db.Trophies.AnyAsync(t => t.NoticeDueAtUtc != null));
    }

    private async Task<Guid> PublishedAsync(ChallengeDraftDTO draft)
    {
        var admin = app.Platform();
        var created = await admin.CreateChallengeAsync(draft);
        await admin.PublishChallengeAsync(created.Id, new(created.Version));
        return created.Id;
    }

    private static async Task FailsAsync(int status, string code, Func<Task> action)
    {
        var failure = await Assert.ThrowsAsync<ApiException<ProblemDetails>>(action);
        Assert.Equal((status, code), (failure.StatusCode, failure.Result.Code));
    }
}
