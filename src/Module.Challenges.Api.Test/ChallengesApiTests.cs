using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Model;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.TestSupport;

namespace VeloTime.Module.Challenges.Api.Test;

public sealed class ChallengesApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2027, 1, 11, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddDays(7);
    private readonly ChallengesApiFactory app = new(database);

    public Task InitializeAsync() => string.IsNullOrEmpty(database.ConnectionString) ? Task.CompletedTask : database.ResetAsync();
    public async Task DisposeAsync() => await app.DisposeAsync();

    internal static ChallengeDraftDTO Draft() => new(new("Christmas laps", "Ride."), new("Julerunder", "Sykle."), SportType.TrackCycling, false,
        [FakeFacilities.Oslo.Id], ChallengeMetric.Laps, null, Start, End, "Europe/Oslo", ChallengeEnrolment.Everyone, [100, 250, 500], true, 48);

    [PostgresFact]
    public async Task Challenge_GoesFromDraftToTrophies_AndNothingChangesTheResultAfterwards()
    {
        var admin = app.Platform();
        var draft = await admin.CreateChallengeAsync(Draft());
        Assert.Equal(ChallengeState.Draft, draft.State);
        Assert.Equal(["Oslo"], draft.Facilities.Select(f => f.Name));
        Assert.False(await app.RefreshAsync());

        var published = await admin.PublishChallengeAsync(draft.Id, new(draft.Version));
        Assert.Equal((ChallengeState.Upcoming, End.AddHours(48)), (published.State, published.SettlesAt));
        Assert.False(await app.RefreshAsync());

        app.Time.Now = Start.AddDays(1);
        var (anne, bo, cato, dina) = (app.Statistics.Rider("Anne", 300), app.Statistics.Rider("Bo", 300), app.Statistics.Rider("Cato", 120), app.Statistics.Rider("Dina", 40));
        Assert.True(await app.RefreshAsync());
        Assert.False(await app.RefreshAsync());
        var running = await admin.GetChallengeStandingsAsync(draft.Id);
        Assert.False(running.IsFinal);
        Assert.Equal([(1, "Anne", 2), (1, "Bo", 2), (3, "Cato", 1), (4, "Dina", 0)], running.Rows.Select(r => (r.Rank, r.RiderName, r.GoalLevel)));

        // A passing that arrives while the result settles still counts.
        app.Time.Now = End.AddHours(47);
        app.Statistics.Rider("Dina", 510, id: dina);
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Settling, (await admin.GetChallengeAsync(draft.Id)).State);
        app.Time.Now = End.AddHours(48);
        Assert.True(await app.RefreshAsync());

        var final = await admin.GetChallengeAsync(draft.Id);
        Assert.Equal((ChallengeState.Final, app.Time.Now), (final.State, final.FinalAt));
        var trophies = await admin.ListChallengeTrophiesAsync(draft.Id);
        Assert.Equal([(ChallengeTrophyKind.Placement, 1, "Dina"), (ChallengeTrophyKind.Placement, 2, "Anne"), (ChallengeTrophyKind.Placement, 2, "Bo"),
                (ChallengeTrophyKind.Goal, 3, "Dina"), (ChallengeTrophyKind.Goal, 2, "Anne"), (ChallengeTrophyKind.Goal, 2, "Bo"), (ChallengeTrophyKind.Goal, 1, "Cato")],
            trophies.Select(t => (t.Kind, t.Level, t.RiderName!)).OrderByDescending(t => t.Kind)
                .ThenBy(t => t.Kind == ChallengeTrophyKind.Placement ? t.Level : -t.Level).ThenBy(t => t.Item3));

        // A recompute, a renamed facility and more time change nothing.
        app.Statistics.Rider("Cato", 9000, id: cato);
        app.Facilities.All = [FakeFacilities.Oslo with { Name = "New name" }];
        app.Time.Advance(TimeSpan.FromDays(30));
        Assert.False(await app.RefreshAsync());
        var result = await admin.GetChallengeStandingsAsync(draft.Id);
        Assert.True(result.IsFinal);
        Assert.Equal([510, 300, 300, 120], result.Rows.Select(r => r.Score));
        await using var db = app.Db();
        var gold = await db.Trophies.SingleAsync(t => t.UserId == dina && t.Kind == ChallengeTrophyKind.Placement);
        Assert.Equal(("Christmas laps", "Julerunder", "laps-gold", "Lap", 510d, 1), (gold.EnglishName, gold.NorwegianName, gold.Artwork, gold.ItemName, gold.Score, gold.Rank));
        Assert.Equal(["Oslo"], gold.Places);
        Assert.Equal(500, (await db.Trophies.SingleAsync(t => t.UserId == dina && t.Kind == ChallengeTrophyKind.Goal)).GoalTarget);
        Assert.Equal(0, await db.Scores.CountAsync());
        Assert.Equal([ChallengeActions.Finalised, ChallengeActions.Published, ChallengeActions.Created],
            (await admin.GetChallengeHistoryAsync(draft.Id)).Select(h => h.Action));
        _ = (anne, bo);
    }

    [PostgresFact]
    public async Task TwoReplicas_GiveEachTrophyOnce()
    {
        var id = await PublishedAsync(Draft());
        for (var i = 0; i < 20; i++) app.Statistics.Rider($"Rider {i}", 100 + i);
        app.Time.Now = End.AddDays(3);

        var turns = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => app.RefreshAsync()));

        Assert.Single(turns, worked => worked);
        await using var db = app.Db();
        Assert.Equal(20 + 3, await db.Trophies.CountAsync(t => t.ChallengeId == id));
        // Even a challenge put back by hand cannot give a rider the same trophy again.
        await db.Database.ExecuteSqlAsync($"UPDATE challenges.challenge SET status = 'Published', final_at_utc = NULL");
        await db.Results.ExecuteDeleteAsync();
        await Assert.ThrowsAsync<DbUpdateException>(app.RefreshAsync);
        Assert.Equal(23, await db.Trophies.CountAsync());
        Assert.Equal(0, await db.Results.CountAsync());
        Assert.Equal(ChallengeStatus.Published, (await db.Challenges.AsNoTracking().SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task PrivateRiders_AreCountedAndGivenGoals_ButNeverNamedOrRanked()
    {
        var id = await PublishedAsync(Draft() with { Enrolment = ChallengeEnrolment.Join });
        var (open, hidden, stranger) = (app.Statistics.Rider("Open", 200), app.Statistics.Rider("Hidden", 600, isPublic: false), app.Statistics.Rider("Stranger", 900));
        await using (var db = app.Db())
        {
            db.Participants.AddRange(new ChallengeParticipant { ChallengeId = id, UserId = open, JoinedAtUtc = Start.UtcDateTime },
                new ChallengeParticipant { ChallengeId = id, UserId = hidden, JoinedAtUtc = Start.UtcDateTime },
                new ChallengeParticipant { ChallengeId = id, UserId = stranger, JoinedAtUtc = Start.UtcDateTime, LeftAtUtc = Start.UtcDateTime });
            await db.SaveChangesAsync();
        }
        app.Time.Now = End.AddDays(3);
        Assert.True(await app.RefreshAsync());

        var admin = app.Platform();
        var standings = await admin.GetChallengeStandingsAsync(id);
        Assert.Equal((2, 1), (standings.RiderCount, standings.PrivateRiderCount));
        Assert.Equal((1, "Open"), standings.Rows.Select(r => (r.Rank, r.RiderName)).Single());
        var trophies = await admin.ListChallengeTrophiesAsync(id);
        var secret = Assert.Single(trophies, t => t.RiderId is null);
        Assert.Equal((ChallengeTrophyKind.Goal, 3, null), (secret.Kind, secret.Level, secret.RiderName));
        Assert.Equal(3, trophies.Count);

        // Going private later hides the name in the frozen result as well.
        app.Statistics.Names[open] = new("Open", false);
        standings = await admin.GetChallengeStandingsAsync(id);
        Assert.Equal((0, 2), (standings.Rows.Count, standings.PrivateRiderCount));
    }

    [PostgresFact]
    public async Task FailedRead_KeepsTheLastStandingAndHoldsBackTheResult()
    {
        var id = await PublishedAsync(Draft());
        app.Statistics.Rider("Anne", 10);
        app.Time.Now = Start.AddHours(1);
        Assert.True(await app.RefreshAsync());
        var admin = app.Platform();

        app.Time.Now = End.AddDays(3);
        app.Statistics.Problem = ChallengeProblems.LapsNeedCorrection;
        Assert.True(await app.RefreshAsync());
        var challenge = await admin.GetChallengeAsync(id);
        Assert.Equal((ChallengeState.Settling, ChallengeProblems.LapsNeedCorrection, Start.AddHours(1)),
            (challenge.State, challenge.StandingsProblem, challenge.StandingsAt));
        await FailsAsync(503, ChallengeErrorCodes.DependencyUnavailable, () => admin.GetChallengeStandingsAsync(id));

        app.Statistics.Problem = null;
        app.Statistics.RecomputePending = true;
        app.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await app.RefreshAsync());
        challenge = await admin.GetChallengeAsync(id);
        Assert.Equal((ChallengeState.Settling, null, true), (challenge.State, challenge.StandingsProblem, challenge.RecomputePending));

        app.Statistics.RecomputePending = false;
        app.Facilities.Fails = true;
        app.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeProblems.FacilitiesUnavailable, (await admin.GetChallengeAsync(id)).StandingsProblem);
        app.Facilities.Fails = false;
        app.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Final, (await admin.GetChallengeAsync(id)).State);
    }

    [PostgresFact]
    public async Task HoldAndFinish_DecideWhenTheResultIsFinal()
    {
        var id = await PublishedAsync(Draft());
        app.Statistics.Rider("Anne", 10);
        var admin = app.Platform();
        app.Time.Now = End.AddHours(1);
        var challenge = await admin.GetChallengeAsync(id);
        challenge = await admin.HoldChallengeAsync(id, new(challenge.Version, "Checking a loop"));
        Assert.Equal((true, "Checking a loop"), (challenge.IsHeld, challenge.HoldReason));
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => admin.FinishChallengeAsync(id, new(challenge.Version)));
        app.Time.Now = End.AddDays(10);
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Settling, (await admin.GetChallengeAsync(id)).State);
        challenge = await admin.ReleaseChallengeAsync(id, new(challenge.Version));
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Final, (await admin.GetChallengeAsync(id)).State);

        // A new challenge over a past period: publishing leaves the settling time, and an admin can end it early.
        var copy = await admin.CopyChallengeAsync(id, null);
        Assert.Equal((ChallengeState.Draft, 1L), (copy.State, copy.Version));
        Assert.Equivalent(challenge.Challenge, copy.Challenge);
        copy = await admin.PublishChallengeAsync(copy.Id, new(copy.Version));
        Assert.Equal((ChallengeState.Settling, app.Time.Now.AddHours(48)), (copy.State, copy.SettlesAt));
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Settling, (await admin.GetChallengeAsync(copy.Id)).State);
        copy = await admin.FinishChallengeAsync(copy.Id, new(copy.Version));
        Assert.True(copy.FinishRequested);
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Final, (await admin.GetChallengeAsync(copy.Id)).State);
    }

    [PostgresFact]
    public async Task CancelledWhileBeingRead_GetsNoStandingAndNoTrophies()
    {
        var id = await PublishedAsync(Draft());
        app.Statistics.Rider("Anne", 1000);
        app.Time.Now = End.AddDays(3);
        var admin = app.Platform();
        app.Statistics.DuringRead = async () => await admin.CancelChallengeAsync(id, new((await admin.GetChallengeAsync(id)).Version));
        Assert.True(await app.RefreshAsync());
        app.Statistics.DuringRead = null;
        Assert.Equal(ChallengeState.Cancelled, (await admin.GetChallengeAsync(id)).State);
        Assert.False(await app.RefreshAsync());
        await using var db = app.Db();
        Assert.Equal((0, 0, 0), (await db.Trophies.CountAsync(), await db.Results.CountAsync(), await db.Scores.CountAsync()));
    }

    [PostgresFact]
    public async Task StartedChallenge_OnlyChangesItsTextsAndSettlingTime()
    {
        var id = await PublishedAsync(Draft());
        var admin = app.Platform();
        var challenge = await admin.GetChallengeAsync(id);
        challenge = await admin.UpdateChallengeAsync(id, new(challenge.Version, Draft() with { Goals = [50], FacilityIds = [FakeFacilities.Oslo.Id, FakeFacilities.Bergen.Id] }));
        Assert.Equal([50], challenge.Challenge.Goals);
        Assert.Equal(["Bergen", "Oslo"], challenge.Facilities.Select(f => f.Name));
        challenge = await admin.UpdateChallengeAsync(id, new(challenge.Version, challenge.Challenge with { Goals = [60, 70], FacilityIds = [FakeFacilities.Bergen.Id] }));
        Assert.Equal([60, 70], (await admin.GetChallengeAsync(id)).Challenge.Goals);
        await FailsAsync(409, ChallengeErrorCodes.VersionConflict, () => admin.UpdateChallengeAsync(id, new(1, Draft())));

        app.Time.Now = Start;
        await FailsAsync(409, ChallengeErrorCodes.Locked, () => admin.UpdateChallengeAsync(id, new(challenge.Version, challenge.Challenge with { Goals = [1] })));
        challenge = await admin.UpdateChallengeAsync(id, new(challenge.Version, challenge.Challenge with { English = new("New name", null), SettlingHours = 12 }));
        Assert.Equal(("New name", End.AddHours(12)), (challenge.Challenge.English.Name, challenge.SettlesAt));
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => admin.DeleteChallengeAsync(id));
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => admin.ArchiveChallengeAsync(id, new(challenge.Version)));

        challenge = await admin.CancelChallengeAsync(id, new(challenge.Version, "Wrong year"));
        challenge = await admin.ArchiveChallengeAsync(id, new(challenge.Version));
        Assert.True(challenge.IsArchived);
        Assert.False((await admin.RestoreChallengeAsync(id, new(challenge.Version))).IsArchived);
    }

    [PostgresFact]
    public async Task Publishing_ChecksFacilitiesItemAndEnrolment()
    {
        var admin = app.Platform();
        await InvalidAsync("facilityIds", ChallengeFieldCodes.OtherSport, () => admin.CreateChallengeAsync(Draft() with { FacilityIds = [FakeFacilities.Rink.Id] }));
        await InvalidAsync("facilityIds", ChallengeFieldCodes.NotFound, () => admin.CreateChallengeAsync(Draft() with { FacilityIds = [Guid.NewGuid()] }));
        await InvalidAsync("statisticsItemId", ChallengeFieldCodes.NotFound,
            () => admin.CreateChallengeAsync(Draft() with { Metric = ChallengeMetric.BestTime, StatisticsItemId = Guid.NewGuid(), Goals = [] }));

        var draft = await admin.CreateChallengeAsync(Draft() with { Enrolment = ChallengeEnrolment.Join });
        app.Time.Now = End;
        await InvalidAsync("enrolment", ChallengeFieldCodes.AlreadyEnded, () => admin.PublishChallengeAsync(draft.Id, new(draft.Version)));
        app.Time.Now = Start;
        app.Facilities.All = [];
        await InvalidAsync("facilityIds", ChallengeFieldCodes.NotFound, () => admin.PublishChallengeAsync(draft.Id, new(draft.Version)));
        await admin.DeleteChallengeAsync(draft.Id);
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => admin.GetChallengeAsync(draft.Id));
    }

    [PostgresFact]
    public async Task AllFacilities_CountsThePublishedOnesOfTheSport_AndKeepsThem()
    {
        var id = await PublishedAsync(Draft() with { AllFacilities = true, FacilityIds = [] });
        app.Time.Now = End.AddDays(3);
        Assert.True(await app.RefreshAsync());
        Assert.Equal([FakeFacilities.Oslo.Id, FakeFacilities.Bergen.Id], app.Statistics.Queries.Single().FacilityIds);
        var admin = app.Platform();
        var final = await admin.GetChallengeAsync(id);
        Assert.Equal(["Bergen", "Oslo"], final.Facilities.Select(f => f.Name));
        Assert.Empty(final.Challenge.FacilityIds);
        Assert.True((await admin.CopyChallengeAsync(id, null)).Challenge.AllFacilities);
    }

    [PostgresFact]
    public async Task AllFacilities_KeepCountingOnceTheyHave_AndNoneIsNeverFinal()
    {
        app.Facilities.All = [FakeFacilities.Oslo, FakeFacilities.Bergen with { IsPublished = false }];
        var id = await PublishedAsync(Draft() with { AllFacilities = true, FacilityIds = [] });
        app.Statistics.Rider("Anne", 200);
        app.Time.Now = Start.AddHours(1);
        Assert.True(await app.RefreshAsync());
        // Oslo's subscription ends and it is removed; Bergen's starts after the end, too late to count.
        app.Facilities.All = [FakeFacilities.Bergen];
        app.Time.Now = End.AddDays(3);
        Assert.True(await app.RefreshAsync());
        Assert.Equal([FakeFacilities.Oslo.Id], app.Statistics.Queries[^1].FacilityIds);
        var admin = app.Platform();
        Assert.Equal((ChallengeState.Final, "Oslo"), ((await admin.GetChallengeAsync(id)).State, (await admin.GetChallengeAsync(id)).Facilities.Single().Name));
        Assert.Equal(1, (await admin.GetChallengeStandingsAsync(id)).RiderCount);

        app.Facilities.All = [FakeFacilities.Unsubscribed];
        var empty = (await admin.CopyChallengeAsync(id, null)).Id;
        await admin.PublishChallengeAsync(empty, new(1));
        app.Time.Advance(TimeSpan.FromDays(3));
        Assert.True(await app.RefreshAsync());
        var waiting = await admin.GetChallengeAsync(empty);
        Assert.Equal((ChallengeState.Settling, ChallengeProblems.NoFacilities), (waiting.State, waiting.StandingsProblem));
        app.Facilities.All = [FakeFacilities.Oslo];
        app.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Final, (await admin.GetChallengeAsync(empty)).State);
    }

    [PostgresFact]
    public async Task MovingAnUpcomingChallengeIntoThePast_LeavesTheWholeSettlingTime()
    {
        var id = await PublishedAsync(Draft());
        var admin = app.Platform();
        var published = app.Time.Now;
        app.Time.Now = Start.AddHours(-1);
        var challenge = await admin.GetChallengeAsync(id);
        challenge = await admin.UpdateChallengeAsync(id, new(challenge.Version, Draft() with { From = published.AddDays(-30), To = published.AddDays(-20) }));
        Assert.Equal((ChallengeState.Settling, app.Time.Now.AddHours(48), published), (challenge.State, challenge.SettlesAt, challenge.PublishedAt));
        Assert.True(await app.RefreshAsync());
        Assert.Equal(ChallengeState.Settling, (await admin.GetChallengeAsync(id)).State);
    }

    [PostgresFact]
    public async Task Distances_AreComparedInMillimetres()
    {
        var id = await PublishedAsync(Draft() with { Metric = ChallengeMetric.Distance, Goals = [1598.4] });
        var summed = Enumerable.Repeat(199.8, 8).Aggregate(0d, (sum, lap) => sum + lap);
        Assert.True(summed < 1598.4);
        app.Statistics.Rider("Summed", summed);
        app.Statistics.Rider("Exact", 1598.4);
        app.Time.Now = End.AddDays(3);
        Assert.True(await app.RefreshAsync());
        Assert.All((await app.Platform().GetChallengeStandingsAsync(id)).Rows, row => Assert.Equal((1, 1598.4, 1), (row.Rank, row.Score, row.GoalLevel)));
    }

    [PostgresFact]
    public async Task FacilityAdmins_RunOnlyChallengesWhereTheyRunEveryFacility()
    {
        var oslo = app.FacilityAdmin(FakeFacilities.Oslo.Id);
        var both = Draft() with { FacilityIds = [FakeFacilities.Oslo.Id, FakeFacilities.Bergen.Id] };
        var own = await oslo.CreateChallengeAsync(Draft());
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => oslo.CreateChallengeAsync(both));
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => oslo.CreateChallengeAsync(Draft() with { AllFacilities = true }));
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => oslo.UpdateChallengeAsync(own.Id, new(own.Version, both)));

        var platform = app.Platform();
        var shared = await platform.CreateChallengeAsync(both);
        await platform.CreateChallengeAsync(Draft() with { AllFacilities = true });
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => oslo.GetChallengeAsync(shared.Id));
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => oslo.CancelChallengeAsync(shared.Id, new(shared.Version)));
        Assert.Equal([own.Id], (await oslo.ListChallengesAsync(null)).Select(c => c.Id));
        Assert.Equal(2, (await app.FacilityAdmin(FakeFacilities.Oslo.Id, FakeFacilities.Bergen.Id).ListChallengesAsync(null)).Count);
        Assert.Equal(3, (await platform.ListChallengesAsync(null)).Count);
        Assert.Equal(2, (await platform.ListChallengesAsync(FakeFacilities.Bergen.Id)).Count);
        Assert.Equal(403, (await Assert.ThrowsAnyAsync<ApiException>(() => app.Admin().ListChallengesAsync(null))).StatusCode);
    }

    [PostgresFact]
    public async Task WithdrawingATrophy_NeedsThePlatformAndAReason_AndKeepsTheRow()
    {
        var id = await PublishedAsync(Draft() with { Goals = [] });
        app.Statistics.Rider("Anne", 10);
        app.Time.Now = End.AddDays(3);
        await app.RefreshAsync();
        var platform = app.Platform();
        var trophy = Assert.Single(await platform.ListChallengeTrophiesAsync(id));

        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => app.FacilityAdmin(FakeFacilities.Oslo.Id).WithdrawChallengeTrophyAsync(id, trophy.Id, new("Not fair")));
        await InvalidAsync("reason", ChallengeFieldCodes.Required, () => platform.WithdrawChallengeTrophyAsync(id, trophy.Id, new(" ")));
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => platform.WithdrawChallengeTrophyAsync(id, Guid.NewGuid(), new("Wrong rider")));
        await platform.WithdrawChallengeTrophyAsync(id, trophy.Id, new("Wrong transponder"));
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => platform.WithdrawChallengeTrophyAsync(id, trophy.Id, new("Again")));

        trophy = Assert.Single(await platform.ListChallengeTrophiesAsync(id));
        Assert.Equal((app.Time.Now, "Wrong transponder"), (trophy.WithdrawnAt, trophy.WithdrawnReason));
        // The reason can say who a private rider is.
        Assert.Equal((app.Time.Now, null), (await app.FacilityAdmin(FakeFacilities.Oslo.Id).ListChallengeTrophiesAsync(id)).Select(t => (t.WithdrawnAt, t.WithdrawnReason)).Single());
        Assert.Equal(ChallengeActions.TrophyWithdrawn, (await platform.GetChallengeHistoryAsync(id)).First().Action);
    }

    [PostgresFact]
    public void EveryRoute_RequiresAuthorization()
    {
        // Info screens read theirs without a token, inside the cluster only (charts/tests/test_challenges_platform.py).
        var violations = EndpointAuthorizationInventory.Violations(app.Services, ["* /alive", "* /health", "GET " + ChallengeRoutes.Screen]);
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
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

    private static async Task InvalidAsync(string field, string code, Func<Task> action)
    {
        var failure = await Assert.ThrowsAsync<ApiException<HttpValidationProblemDetails>>(action);
        Assert.Equal([code], failure.Result.Errors[field]);
    }
}
