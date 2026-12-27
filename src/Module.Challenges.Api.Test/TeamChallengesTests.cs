using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Challenges.Client;
using VeloTime.Module.Challenges.Interface;
using VeloTime.TestSupport;

namespace VeloTime.Module.Challenges.Api.Test;

/// <summary>Teams: making and joining them, what an admin may do, how they are ranked and who gets the trophies.</summary>
public sealed class TeamChallengesTests(PostgresFixture database) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2027, 1, 11, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddDays(7);
    private static readonly ChallengeDraftDTO Teams = ChallengesApiTests.Draft() with
    {
        Enrolment = ChallengeEnrolment.Join, Teams = new(ChallengeTeamRule.Total, null, 3, true)
    };
    private readonly ChallengesApiFactory app = new(database);

    public Task InitializeAsync() => string.IsNullOrEmpty(database.ConnectionString) ? Task.CompletedTask : database.ResetAsync();
    public async Task DisposeAsync() => await app.DisposeAsync();

    [PostgresFact]
    public async Task Riders_MakeATeamAndInviteByLink_UntilTheStart()
    {
        var id = await PublishedAsync(Teams);
        var (anne, bo, cato, dina) = (app.Statistics.Rider("Anne", 100), app.Statistics.Rider("Bo", 50), app.Statistics.Rider("Cato", 25), app.Statistics.Rider("Dina", 10));

        var red = await app.Rider(anne).CreateTeamAsync(id, new("  Red   riders "));
        Assert.Equal(("Red riders", true, false, 3), (red.Name, red.IsCaptain, red.IsLocked, red.MaximumMembers));
        var token = red.InviteToken!;
        Assert.Equal(("Red riders", 1, 3), await PreviewAsync(app.Rider(bo), id, token));
        var joined = await app.Rider(bo).JoinTeamAsync(id, new(token));
        Assert.Equal((false, null), (joined.IsCaptain, joined.InviteToken));
        Assert.Equal([("Anne", true, false), ("Bo", false, true)], joined.Members.Select(m => (m.Name!, m.IsCaptain, m.IsMe)));
        // Joining a team joins the challenge; the same link twice changes nothing.
        Assert.Equal("Red riders", (await app.Rider(bo).GetRiderChallengeAsync(id)).Progress!.Team!.Name);
        Assert.Equal(2, (await app.Rider(bo).JoinTeamAsync(id, new(token))).Members.Count);

        await FailsAsync(409, ChallengeErrorCodes.AlreadyInTeam, () => app.Rider(bo).CreateTeamAsync(id, new("Blue")));
        Assert.Equal(ChallengeFieldCodes.Taken, await NameErrorAsync(() => app.Rider(cato).CreateTeamAsync(id, new("RED riders"))));
        Assert.Equal(ChallengeFieldCodes.Invalid, await NameErrorAsync(() => app.Rider(cato).CreateTeamAsync(id, new("Red\u200b riders"))));
        // One character that is compared as eighteen.
        Assert.Equal(ChallengeFieldCodes.Invalid, await NameErrorAsync(() => app.Rider(cato).CreateTeamAsync(id, new(new string('\uFDFA', 40)))));
        // A refused team does not leave the rider in the challenge.
        Assert.Null((await app.Rider(cato).GetRiderChallengeAsync(id)).Progress);
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => app.Rider(cato).JoinTeamAsync(id, new("wrong")));
        await app.Rider(cato).JoinTeamAsync(id, new(token));
        await FailsAsync(409, ChallengeErrorCodes.TeamFull, () => app.Rider(dina).JoinTeamAsync(id, new(token)));

        app.Time.Now = Start;
        await FailsAsync(409, ChallengeErrorCodes.TeamsLocked, () => app.Rider(dina).JoinTeamAsync(id, new(token)));
        await FailsAsync(409, ChallengeErrorCodes.TeamsLocked, () => app.Rider(dina).PreviewTeamAsync(id, new(token)));
        await FailsAsync(409, ChallengeErrorCodes.TeamsLocked, () => app.Rider(dina).CreateTeamAsync(id, new("Late")));
        await FailsAsync(409, ChallengeErrorCodes.TeamsLocked, () => app.Rider(anne).RenameTeamAsync(id, new("Late")));
        await FailsAsync(409, ChallengeErrorCodes.TeamsLocked, () => app.Rider(bo).LeaveTeamAsync(id));
        var locked = await app.Rider(anne).GetOwnTeamAsync(id);
        Assert.Equal((true, null), (locked.IsLocked, locked.InviteToken));
        await app.Rider(dina).JoinChallengeAsync(id);
        Assert.Null((await app.Rider(dina).GetRiderChallengeAsync(id)).Progress!.Team);
    }

    [PostgresFact]
    public async Task Captain_RenamesRemovesAndReplacesTheLink_AndIsFollowedWhenLeaving()
    {
        var id = await PublishedAsync(Teams);
        var (anne, bo, cato) = (app.Statistics.Rider("Anne", 100), app.Statistics.Rider("Bo", 50), app.Statistics.Rider("Cato", 25));
        var token = (await app.Rider(anne).CreateTeamAsync(id, new("Red"))).InviteToken!;
        await app.Rider(bo).JoinTeamAsync(id, new(token));
        app.Time.Advance(TimeSpan.FromMinutes(1));
        var team = await app.Rider(cato).JoinTeamAsync(id, new(token));

        foreach (var refused in new Func<Task>[] { () => app.Rider(bo).RenameTeamAsync(id, new("Mine")), () => app.Rider(bo).ReplaceTeamInviteAsync(id),
                     () => app.Rider(bo).RemoveTeamMemberAsync(id, team.Members[0].Id) })
            await FailsAsync(403, ChallengeErrorCodes.Forbidden, refused);
        Assert.Equal("RED", (await app.Rider(anne).RenameTeamAsync(id, new("RED"))).Name);

        var after = await app.Rider(anne).RemoveTeamMemberAsync(id, team.Members.Single(m => m.Name == "Cato").Id);
        Assert.Equal(["Anne", "Bo"], after.Members.Select(m => m.Name));
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => app.Rider(cato).JoinTeamAsync(id, new(token)));
        Assert.NotNull((await app.Rider(cato).GetRiderChallengeAsync(id)).Progress);

        await app.Rider(anne).LeaveTeamAsync(id);
        Assert.True((await app.Rider(bo).GetOwnTeamAsync(id)).IsCaptain);
        await app.Rider(bo).LeaveChallengeAsync(id);
        Assert.Equal(0, (await app.Rider(bo).GetRiderChallengeAsync(id)).TeamCount);
        Assert.Equal("Red", (await app.Rider(anne).CreateTeamAsync(id, new("Red"))).Name);
    }

    [PostgresFact]
    public async Task Total_CountsPrivateMembersWithoutShowingThem_AndGivesEveryoneTheTeamsTrophy()
    {
        var id = await PublishedAsync(Teams with { Goals = [] });
        var (anne, hidden, bo, idle, cato) = (app.Statistics.Rider("Anne", 100), app.Statistics.Rider("Hidden", 60, isPublic: false), app.Statistics.Rider("Bo", 120),
            app.Statistics.Rider("Idle", 0), app.Statistics.Rider("Cato", 40));
        await TeamAsync(id, "Red", anne, hidden);
        await TeamAsync(id, "Blue", bo, idle, cato);
        app.Statistics.Riders.RemoveAll(r => r.UserId == idle);

        app.Time.Now = Start.AddDays(1);
        await app.RefreshAsync();
        var ranking = await app.Rider(anne).GetChallengeRankingAsync(id);
        Assert.Equal([(1, "Blue", 3, false, 160d), (1, "Red", 2, true, 160d)], ranking.Teams.Select(t => (t.Rank!.Value, t.Name, t.MemberCount, t.IsMine, t.Score!.Value)));
        Assert.Equal(["Bo", "Anne", "Cato"], ranking.Rows.Select(r => r.RiderName));
        var seen = await app.Rider(anne).GetOwnTeamAsync(id);
        Assert.Equal([("Anne", 100d, true), (null, null, false)], seen.Members.Select(m => (m.Name, m.Score, m.Counts)));
        Assert.Equal([(null, null), ("Hidden", 60d)], (await app.Rider(hidden).GetOwnTeamAsync(id)).Members.Where(m => m.IsMe).Select(m => (m.Name, m.Score)).Prepend((null, null)));
        Assert.Equal((160d, 1), ((await app.Rider(hidden).GetRiderChallengeAsync(id)).Progress!.Team!.Score, (await app.Rider(hidden).GetRiderChallengeAsync(id)).Progress!.Team!.Rank));

        app.Time.Now = End.AddHours(48);
        app.Statistics.Rider("Anne", 101, id: anne);
        await app.RefreshAsync();
        var trophy = Assert.Single(await app.Rider(hidden).ListOwnTrophiesAsync());
        Assert.Equal((ChallengeTrophyKind.TeamPlacement, 1, "Red", 161d, 1, "laps-gold"), (trophy.Kind, trophy.Level, trophy.TeamName, trophy.Score, trophy.Rank, trophy.Artwork));
        Assert.Empty(await app.Rider(idle).ListOwnTrophiesAsync());
        Assert.Equal([(ChallengeTrophyKind.TeamPlacement, 2), (ChallengeTrophyKind.Placement, 1)], (await app.Rider(bo).ListOwnTrophiesAsync()).Select(t => (t.Kind, t.Level)));

        // The result stays; only a name can still be changed, and the trophy keeps the one it was won with.
        app.Statistics.Rider("Bo", 5000, id: bo);
        Assert.False(await app.RefreshAsync());
        var admin = app.Platform();
        var red = (await admin.ListChallengeTeamsAsync(id)).Teams[0];
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => admin.RemoveChallengeTeamAsync(id, red.Id));
        await admin.RenameChallengeTeamAsync(id, red.Id, new("Reds"));
        Assert.Equal([("Reds", 161d), ("Blue", 160d)], (await app.Rider(anne).GetChallengeRankingAsync(id)).Teams.Select(t => (t.Name, t.Score!.Value)));
        Assert.Equal("Red", Assert.Single(await app.Rider(hidden).ListOwnTrophiesAsync()).TeamName);

        await app.SendNoticesAsync();
        Assert.Equal("You took first place and your team Blue took second place in the challenge “Christmas laps”. The trophies are on your Trophies page.",
            app.Notices.Sent.Single(n => n.UserId == bo).English.Body);
        Assert.Equal("Laget ditt Red tok førsteplassen i utfordringen «Julerunder». Du finner trofeet på siden Trofeer.", app.Notices.Sent.Single(n => n.UserId == hidden).Norwegian.Body);
    }

    [PostgresFact]
    public async Task TeamGoals_AreMeasuredOnTheTeamsScore_AndGiveEveryoneWhoCountedATrophy()
    {
        var id = await PublishedAsync(Teams with { Goals = [50], Teams = Teams.Teams! with { Goals = [300, 150] } });
        var rules = (await app.Platform().GetChallengeAsync(id)).Challenge.Teams!;
        Assert.Equal([150, 300], rules.Goals!);
        var (anne, hidden, bo, idle) = (app.Statistics.Rider("Anne", 100), app.Statistics.Rider("Hidden", 60, isPublic: false), app.Statistics.Rider("Bo", 120),
            app.Statistics.Rider("Idle", 0));
        await TeamAsync(id, "Red", anne, hidden, idle);
        await TeamAsync(id, "Blue", bo);
        app.Statistics.Riders.RemoveAll(r => r.UserId == idle);
        app.Time.Now = Start.AddDays(1);
        await app.RefreshAsync();
        Assert.Equal([("Red", 1), ("Blue", 0)], (await app.Rider(anne).GetChallengeRankingAsync(id)).Teams.Select(t => (t.Name, t.GoalLevel)));
        Assert.Equal(1, (await app.Rider(hidden).GetRiderChallengeAsync(id)).Progress!.Team!.GoalLevel);

        // The screen shows the goals of those it ranks.
        var client = new ChallengesClient(app.CreateClient());
        var screen = await client.GetScreenChallengeAsync(FakeFacilities.Oslo.Id, id, 10, true);
        Assert.Equal([(150d, 1), (300d, 0)], screen.Goals.Select(g => (g.Target, g.ReachedCount)));
        Assert.Equal([1, 0], screen.Rows.Select(r => r.GoalLevel));
        Assert.Equal([(50d, 3)], (await client.GetScreenChallengeAsync(FakeFacilities.Oslo.Id, id, 10, null)).Goals.Select(g => (g.Target, g.ReachedCount)));

        // Goals are rules: they stand from the start, while a text can still change.
        var admin = app.Platform();
        var saved = await admin.GetChallengeAsync(id);
        await FailsAsync(409, ChallengeErrorCodes.Locked, () => admin.UpdateChallengeAsync(id, new(saved.Version, saved.Challenge with { Teams = rules with { Goals = [150] } })));
        await admin.UpdateChallengeAsync(id, new(saved.Version, saved.Challenge with { SettlingHours = 24 }));

        // A rider who is moved takes the goal along at once.
        var teams = await admin.ListChallengeTeamsAsync(id);
        await admin.MoveChallengeRiderAsync(id, teams.Riders.Single(r => r.Name == "Anne").Id, new(teams.Teams.Single(t => t.Name == "Blue").Id));
        Assert.Equal([("Blue", 1), ("Red", 0)], (await app.Rider(anne).GetChallengeRankingAsync(id)).Teams.Select(t => (t.Name, t.GoalLevel)));

        app.Time.Now = End.AddHours(48);
        app.Statistics.Rider("Anne", 180, id: anne);
        await app.RefreshAsync();
        Assert.Equal([(ChallengeTrophyKind.TeamGoal, 2, "Blue", 300d, 300d, "laps-goal-2"), (ChallengeTrophyKind.TeamPlacement, 1, "Blue", 300d, null, "laps-gold"),
                (ChallengeTrophyKind.Placement, 2, null, 120d, null, "laps-silver"), (ChallengeTrophyKind.Goal, 1, null, 120d, 50d, "laps-goal-1")],
            (await app.Rider(bo).ListOwnTrophiesAsync()).Select(t => (t.Kind, t.Level, t.TeamName, t.Score, t.GoalTarget, t.Artwork)));
        Assert.Equal([ChallengeTrophyKind.TeamPlacement, ChallengeTrophyKind.Goal], (await app.Rider(hidden).ListOwnTrophiesAsync()).Select(t => t.Kind));
        Assert.Empty(await app.Rider(idle).ListOwnTrophiesAsync());

        await app.SendNoticesAsync();
        var notice = app.Notices.Sent.Single(n => n.UserId == bo);
        Assert.Equal(("You won four trophies", "Du har vunnet fire trofeer"), (notice.English.Title, notice.Norwegian.Title));
        Assert.StartsWith("You took second place, reached goal 1 and your team Blue took first place and reached goal 2 in the challenge", notice.English.Body);
        Assert.StartsWith("Du tok andreplassen, nådde mål 1 og laget ditt Blue tok førsteplassen og nådde mål 2 i utfordringen", notice.Norwegian.Body);
    }

    [PostgresFact]
    public async Task ACopyWithTheTeams_TakesRidersBackWhenTheyJoinThemselves()
    {
        var first = await PublishedAsync(Teams);
        var (anne, bo, cato, dina) = (app.Statistics.Rider("Anne", 1), app.Statistics.Rider("Bo", 1), app.Statistics.Rider("Cato", 1), app.Statistics.Rider("Dina", 1));
        await TeamAsync(first, "Red", anne, bo, cato);
        await TeamAsync(first, "Blue", dina);
        var admin = app.Platform();
        Assert.Empty((await admin.ListChallengeTeamsAsync((await admin.CopyChallengeAsync(first, null)).Id)).Teams);

        // A copy of a copy still leads to where the riders were.
        var between = await admin.CopyChallengeAsync(first, true);
        Assert.Equal((ChallengeActions.Created, "teams=2"), (await admin.GetChallengeHistoryAsync(between.Id)).Select(h => (h.Action, h.Detail)).Single());
        var draft = await admin.CopyChallengeAsync(between.Id, true);
        var teams = await admin.ListChallengeTeamsAsync(draft.Id);
        Assert.Equal([("Blue", 0), ("Red", 0)], teams.Teams.Select(t => (t.Name, t.MemberCount)));
        Assert.Empty(teams.Riders);
        // An admin can tidy the teams up before publishing.
        await admin.RenameChallengeTeamAsync(draft.Id, teams.Teams[0].Id, new("Azure"));
        var id = (await admin.PublishChallengeAsync(draft.Id, new(draft.Version))).Id;

        var offered = await app.Rider(anne).GetRiderChallengeAsync(id);
        Assert.Equal(("Red", 0, null), (offered.PreviousTeam, offered.TeamCount, offered.Progress));
        Assert.Null((await app.Rider(app.Statistics.Rider("New", 1)).GetRiderChallengeAsync(id)).PreviousTeam);
        var joined = await app.Rider(anne).JoinChallengeAsync(id);
        Assert.Equal(("Red", null, 1), (joined.Progress!.Team!.Name, joined.PreviousTeam, joined.TeamCount));
        // The first one back leads the team, and has a link of its own to share.
        var red = await app.Rider(anne).GetOwnTeamAsync(id);
        Assert.True(red.IsCaptain);
        Assert.NotEqual((await app.Rider(anne).GetOwnTeamAsync(first)).InviteToken, red.InviteToken);

        // Taken off the team, a rider does not walk back in by joining again.
        await app.Rider(bo).JoinChallengeAsync(id);
        await app.Rider(anne).RemoveTeamMemberAsync(id, (await app.Rider(anne).GetOwnTeamAsync(id)).Members.Single(m => m.Name == "Bo").Id);
        await app.Rider(bo).LeaveChallengeAsync(id);
        Assert.Null((await app.Rider(bo).GetRiderChallengeAsync(id)).PreviousTeam);
        Assert.Null((await app.Rider(bo).JoinChallengeAsync(id)).Progress!.Team);

        // Full with others: joining works, without the team.
        foreach (var name in new[] { "Eva", "Finn" }) await app.Rider(app.Statistics.Rider(name, 1)).JoinTeamAsync(id, new((await app.Rider(anne).GetOwnTeamAsync(id)).InviteToken));
        Assert.Null((await app.Rider(cato).GetRiderChallengeAsync(id)).PreviousTeam);
        Assert.Null((await app.Rider(cato).JoinChallengeAsync(id)).Progress!.Team);

        // Teams are locked from the start, and one nobody came to is no longer listed.
        Assert.Equal(["Azure", "Red"], (await app.Rider(anne).GetChallengeRankingAsync(id)).Teams.Select(t => t.Name));
        app.Time.Now = Start;
        Assert.Null((await app.Rider(dina).GetRiderChallengeAsync(id)).PreviousTeam);
        Assert.Null((await app.Rider(dina).JoinChallengeAsync(id)).Progress!.Team);
        Assert.Equal(["Red"], (await app.Rider(anne).GetChallengeRankingAsync(id)).Teams.Select(t => t.Name));
    }

    [PostgresFact]
    public async Task ACopiedTeamStaysForTheOthers_WhenTheFirstOneBackLeavesIt()
    {
        var first = await PublishedAsync(Teams);
        var (anne, bo) = (app.Statistics.Rider("Anne", 1), app.Statistics.Rider("Bo", 1));
        await TeamAsync(first, "Red", anne, bo);
        var admin = app.Platform();
        // Published and cancelled before anyone came: its copy still leads to where the riders were.
        var cancelled = await PublishedCopyAsync(first);
        await admin.CancelChallengeAsync(cancelled, new((await admin.GetChallengeAsync(cancelled)).Version));
        var id = await PublishedCopyAsync(cancelled);
        await app.Rider(anne).JoinChallengeAsync(id);
        await app.Rider(anne).LeaveTeamAsync(id);
        Assert.Equal("Blue", (await app.Rider(anne).CreateTeamAsync(id, new("Blue"))).Name);
        Assert.Equal("Red", (await app.Rider(bo).JoinChallengeAsync(id)).Progress!.Team!.Name);
        Assert.True((await app.Rider(bo).GetOwnTeamAsync(id)).IsCaptain);
        // A team made here was not copied, and goes with its last member.
        await app.Rider(anne).LeaveChallengeAsync(id);
        Assert.Equal(["Red"], (await admin.ListChallengeTeamsAsync(id)).Teams.Select(t => t.Name));
    }

    [PostgresFact]
    public async Task ARiderIsBackOnTheirLatestTeam_WhenTheTeamsComeFromDifferentChallenges()
    {
        foreach (var (before, latest) in new[] { ("Blue", "Red"), ("Red", "Blue") })
        {
            var first = await PublishedAsync(Teams);
            var (anne, bo) = (app.Statistics.Rider("Anne", 1), app.Statistics.Rider("Bo", 1));
            await TeamAsync(first, before, anne);
            await TeamAsync(first, latest, bo);
            // Nobody comes back to Anne's old team, so its next copy still points to the first challenge.
            var second = await PublishedCopyAsync(first);
            await app.Rider(bo).JoinChallengeAsync(second);
            await app.Rider(anne).JoinTeamAsync(second, new((await app.Rider(bo).GetOwnTeamAsync(second)).InviteToken!));
            var third = await PublishedCopyAsync(second);

            Assert.Equal(latest, (await app.Rider(anne).GetRiderChallengeAsync(third)).PreviousTeam);
            Assert.Equal(latest, (await app.Rider(anne).JoinChallengeAsync(third)).Progress!.Team!.Name);
        }
    }

    private async Task<Guid> PublishedCopyAsync(Guid from)
    {
        var copy = await app.Platform().CopyChallengeAsync(from, true);
        return (await app.Platform().PublishChallengeAsync(copy.Id, new(copy.Version))).Id;
    }

    [PostgresFact]
    public async Task ADraftLosesItsCopiedTeamsWithTheTeamRules_AndOutlivesTheChallengeItCameFrom()
    {
        var admin = app.Platform();
        var source = await admin.CreateChallengeAsync(Teams);
        await admin.CreateChallengeTeamAsync(source.Id, new("Red"));
        var copy = await admin.CopyChallengeAsync(source.Id, true);
        await admin.DeleteChallengeAsync(source.Id);
        Assert.Equal("Red", Assert.Single((await admin.ListChallengeTeamsAsync(copy.Id)).Teams).Name);
        var alone = await admin.UpdateChallengeAsync(copy.Id, new(copy.Version, copy.Challenge with { Teams = null }));
        await admin.UpdateChallengeAsync(copy.Id, new(alone.Version, copy.Challenge));
        Assert.Empty((await admin.ListChallengeTeamsAsync(copy.Id)).Teams);
        await admin.DeleteChallengeAsync(copy.Id);
    }

    [PostgresFact]
    public async Task BestTime_IsTheAverageOfTheFastest_AndNeedsEnoughOfThem()
    {
        var id = await PublishedAsync(Teams with
        {
            Metric = ChallengeMetric.BestTime, StatisticsItemId = FakeStatistics.Item, Goals = [], Teams = new(ChallengeTeamRule.BestMembers, 2, 3, false)
        });
        var (a, b, c, d) = (app.Statistics.Rider("A", 11), app.Statistics.Rider("B", 12), app.Statistics.Rider("C", 15), app.Statistics.Rider("D", 10));
        await TeamAsync(id, "Three", a, b, c);
        await TeamAsync(id, "One", d);
        app.Time.Now = End.AddHours(48);
        await app.RefreshAsync();

        var ranking = await app.Rider(a).GetChallengeRankingAsync(id);
        Assert.Equal([(1, "Three", 11.5), (null, "One", null)], ranking.Teams.Select(t => (t.Rank, t.Name, t.Score)));
        // Only the teams are ranked, so no rider has a place or its trophy, and nobody is reported as private.
        Assert.Equal((0, 0), (ranking.Rows.Count, ranking.PrivateRiderCount));
        Assert.Null((await app.Rider(d).GetRiderChallengeAsync(id)).Progress!.Rank);
        Assert.Empty(await app.Rider(d).ListOwnTrophiesAsync());
        Assert.Single(await app.Rider(b).ListOwnTrophiesAsync());
        Assert.Empty(await app.Rider(c).ListOwnTrophiesAsync());

        var screen = await new ChallengesClient(app.CreateClient()).GetScreenChallengeAsync(FakeFacilities.Oslo.Id, id, 10, null);
        Assert.Equal((2, "Three", 11.5), (screen.TeamCount, Assert.Single(screen.Rows).RiderName, screen.Rows[0].Score));
    }

    [PostgresFact]
    public async Task Admins_CorrectTeamsAfterTheStart_AndTheScoreMovesAtOnce()
    {
        var id = await PublishedAsync(Teams);
        var (anne, bo, hidden) = (app.Statistics.Rider("Anne", 100), app.Statistics.Rider("Bo", 50), app.Statistics.Rider("Hidden", 30, isPublic: false));
        await TeamAsync(id, "Red", anne, bo);
        await app.Rider(hidden).JoinChallengeAsync(id);
        app.Time.Now = Start.AddDays(1);
        await app.RefreshAsync();
        var admin = app.FacilityAdmin(FakeFacilities.Oslo.Id);

        var made = await admin.CreateChallengeTeamAsync(id, new("Blue"));
        Assert.Equal([null, "Anne", "Bo"], made.Riders.Select(r => r.Name));
        Assert.Equal((null, null), (made.Riders[0].TeamId, made.Riders[0].Score));
        Assert.All(made.Teams, t => Assert.Null(t.InviteToken));
        Guid Team(string name) => made.Teams.Single(t => t.Name == name).Id;
        await admin.MoveChallengeRiderAsync(id, made.Riders[0].Id, new(Team("Blue")));
        var moved = await admin.MoveChallengeRiderAsync(id, made.Riders.Single(r => r.Name == "Anne").Id, new(Team("Blue")));
        Assert.Equal([("Blue", 2, 130d), ("Red", 1, 50d)], moved.Teams.Select(t => (t.Name, t.MemberCount, t.Score!.Value)));
        Assert.True((await app.Rider(bo).GetOwnTeamAsync(id)).IsCaptain);

        var removed = await admin.RemoveChallengeTeamAsync(id, Team("Red"));
        Assert.Equal((1, 1), (removed.Teams[0].Rank, removed.Teams.Count));
        Assert.Null((await app.Rider(bo).GetRiderChallengeAsync(id)).Progress!.Team);
        await app.Rider(anne).LeaveChallengeAsync(id);
        Assert.Equal(30, (await app.Rider(hidden).GetRiderChallengeAsync(id)).Progress!.Team!.Score);

        Assert.Equal([(ChallengeActions.TeamRemoved, "Red"), (ChallengeActions.TeamMemberMoved, "Red → Blue"), (ChallengeActions.TeamMemberMoved, "– → Blue"), (ChallengeActions.TeamCreated, "Blue")],
            (await admin.GetChallengeHistoryAsync(id)).Take(4).Select(h => (h.Action, h.Detail)));
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => app.FacilityAdmin(FakeFacilities.Bergen.Id).ListChallengeTeamsAsync(id));
        await FailsAsync(403, ChallengeErrorCodes.Forbidden, () => app.FacilityAdmin(FakeFacilities.Bergen.Id).CreateChallengeTeamAsync(id, new("Mine")));
    }

    [PostgresFact]
    public async Task Screens_RankTheTeamsWhenAsked()
    {
        var id = await PublishedAsync(Teams);
        await TeamAsync(id, "Red", app.Statistics.Rider("Anne", 100), app.Statistics.Rider("Bo", 50));
        var screen = new ChallengesClient(app.CreateClient());
        Assert.Equal((1, 0), ((await screen.GetScreenChallengeAsync(FakeFacilities.Oslo.Id, id, 10, true)).TeamCount, (await screen.GetScreenChallengeAsync(FakeFacilities.Oslo.Id, id, 10, true)).Rows.Count));
        app.Time.Now = Start.AddDays(1);
        await app.RefreshAsync();
        Assert.Equal([(1, "Red", 150d)], (await screen.GetScreenChallengeAsync(FakeFacilities.Oslo.Id, id, 10, true)).Rows.Select(r => (r.Rank, r.RiderName, r.Score)));
        var riders = await screen.GetScreenChallengeAsync(FakeFacilities.Oslo.Id, id, 10, null);
        Assert.Equal((null, 2, 2), (riders.TeamCount, riders.RiderCount, riders.Rows.Count));
    }

    [PostgresFact]
    public async Task Rules_MustFitTheTeamsThatExist_AndTheStart()
    {
        var admin = app.Platform();
        var id = await PublishedAsync(Teams);
        await TeamAsync(id, "Red", app.Statistics.Rider("Anne", 1), app.Statistics.Rider("Bo", 1), app.Statistics.Rider("Cato", 1));
        var version = (await admin.GetChallengeAsync(id)).Version;
        await InvalidAsync("teams", ChallengeFieldCodes.InUse, () => admin.UpdateChallengeAsync(id, new(version, Teams with { Teams = null })));
        await InvalidAsync("teams.maximumMembers", ChallengeFieldCodes.TooFew,
            () => admin.UpdateChallengeAsync(id, new(version, Teams with { Teams = Teams.Teams! with { MaximumMembers = 2 } })));
        Assert.Equal(5, (await admin.UpdateChallengeAsync(id, new(version, Teams with { Teams = Teams.Teams! with { MaximumMembers = 5 } }))).Challenge.Teams!.MaximumMembers);

        app.Time.Now = Start.AddMinutes(1);
        var late = await admin.CreateChallengeAsync(Teams);
        await InvalidAsync("from", ChallengeFieldCodes.AlreadyStarted, () => admin.PublishChallengeAsync(late.Id, new(late.Version)));
        var alone = await PublishedAsync(Teams with { Teams = null });
        await FailsAsync(409, ChallengeErrorCodes.WrongState, () => app.Rider(Guid.NewGuid()).CreateTeamAsync(alone, new("Red")));
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => app.Rider(Guid.NewGuid()).GetOwnTeamAsync(id));
    }

    [PostgresFact]
    public async Task NewRules_WaitForATeamBeingMade()
    {
        var admin = app.Platform();
        var id = await PublishedAsync(Teams);
        var version = (await admin.GetChallengeAsync(id)).Version;
        await using var db = app.Db();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM challenges.challenge WHERE id = {id} FOR UPDATE");
        db.Teams.Add(new() { Id = Guid.NewGuid(), ChallengeId = id, Name = "Red", NameKey = "RED", InviteToken = "red", CreatedAtUtc = app.Time.Now.UtcDateTime });
        await db.SaveChangesAsync();
        var update = admin.UpdateChallengeAsync(id, new(version, Teams with { Teams = null }));
        await Task.WhenAny(update, Task.Delay(TimeSpan.FromSeconds(1)));
        Assert.False(update.IsCompleted);
        await transaction.CommitAsync();
        await InvalidAsync("teams", ChallengeFieldCodes.InUse, () => update);
    }

    [PostgresFact]
    public async Task ARiderAnAdminTakesOffATeam_CannotUseTheOldLink()
    {
        var admin = app.Platform();
        var id = await PublishedAsync(Teams);
        var bo = app.Statistics.Rider("Bo", 1);
        var token = (await app.Rider(app.Statistics.Rider("Anne", 1)).CreateTeamAsync(id, new("Red"))).InviteToken!;
        await app.Rider(bo).JoinTeamAsync(id, new(token));
        var after = await admin.MoveChallengeRiderAsync(id, (await admin.ListChallengeTeamsAsync(id)).Riders.Single(r => r.Name == "Bo").Id, new((Guid?)null));
        await FailsAsync(404, ChallengeErrorCodes.NotFound, () => app.Rider(bo).JoinTeamAsync(id, new(token)));
        Assert.Equal(2, (await app.Rider(bo).JoinTeamAsync(id, new(after.Teams[0].InviteToken))).Members.Count);
    }

    [PostgresFact]
    public async Task ARiderWhoLeftThroughTheReleaseBefore_DoesNotKeepTheTeamInPlace()
    {
        var id = await PublishedAsync(Teams);
        var (anne, bo) = (app.Statistics.Rider("Anne", 1), app.Statistics.Rider("Bo", 1));
        await TeamAsync(id, "Red", anne, bo);
        await using var db = app.Db();
        // It knows nothing of teams, so it only sets the time.
        var left = app.Time.Now.UtcDateTime;
        await db.Participants.Where(p => p.UserId == bo).ExecuteUpdateAsync(set => set.SetProperty(p => p.LeftAtUtc, left));
        await app.Rider(anne).LeaveTeamAsync(id);
        Assert.Equal(0, await db.Teams.CountAsync());
        Assert.Null((await app.Rider(bo).JoinChallengeAsync(id)).Progress!.Team);
    }

    [PostgresFact]
    public async Task ManyRidersAtOnce_NeverFillATeamBeyondItsSize()
    {
        var id = await PublishedAsync(Teams);
        var token = (await app.Rider(app.Statistics.Rider("Anne", 1)).CreateTeamAsync(id, new("Red"))).InviteToken!;
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            try { await app.Rider(app.Statistics.Rider($"Rider {i}", 1)).JoinTeamAsync(id, new(token)); return true; }
            catch (ApiException<ProblemDetails> e) when (e.Result.Code == ChallengeErrorCodes.TeamFull) { return false; }
        }));
        Assert.Equal(2, answers.Count(joined => joined));
        await using var db = app.Db();
        Assert.Equal(3, await db.Participants.CountAsync(p => p.TeamId != null));
    }

    private async Task TeamAsync(Guid id, string name, params Guid[] riders)
    {
        var token = (await app.Rider(riders[0]).CreateTeamAsync(id, new(name))).InviteToken!;
        foreach (var rider in riders[1..])
        {
            app.Time.Advance(TimeSpan.FromSeconds(1));
            await app.Rider(rider).JoinTeamAsync(id, new(token));
        }
    }

    private static async Task<(string, int, int)> PreviewAsync(IChallengesClient client, Guid id, string token) =>
        await client.PreviewTeamAsync(id, new(token)) is var team ? (team.Name, team.MemberCount, team.MaximumMembers) : default;

    private async Task<Guid> PublishedAsync(ChallengeDraftDTO draft)
    {
        var admin = app.Platform();
        var created = await admin.CreateChallengeAsync(draft);
        return (await admin.PublishChallengeAsync(created.Id, new(created.Version))).Id;
    }

    private static async Task<string> NameErrorAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<ApiException<HttpValidationProblemDetails>>(action)).Result.Errors["name"].Single();

    private static async Task InvalidAsync(string field, string code, Func<Task> action) =>
        Assert.Equal([code], (await Assert.ThrowsAsync<ApiException<HttpValidationProblemDetails>>(action)).Result.Errors[field]);

    private static async Task FailsAsync(int status, string code, Func<Task> action)
    {
        var failure = await Assert.ThrowsAsync<ApiException<ProblemDetails>>(action);
        Assert.Equal((status, code), (failure.StatusCode, failure.Result.Code));
    }
}
