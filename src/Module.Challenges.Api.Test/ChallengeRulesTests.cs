using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Challenges.Service;

namespace VeloTime.Module.Challenges.Api.Test;

public sealed class ChallengeRulesTests
{
    [Fact]
    public void Ranks_ShareAPlaceAndSkipTheNext_AndLeavePrivateRidersOut()
    {
        var (a, b, c, d, hidden) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var ranks = ChallengeRules.Ranks(ChallengeMetric.Laps, [Score(c, 80), Score(a, 100), Score(hidden, 500, false), Score(b, 100), Score(d, 10)]);
        Assert.Equal((1, 1, 3, 4), (ranks[a], ranks[b], ranks[c], ranks[d]));
        Assert.False(ranks.ContainsKey(hidden));
    }

    [Fact]
    public void Ranks_PutTheLowestBestTimeFirst()
    {
        var (fast, slow) = (Guid.NewGuid(), Guid.NewGuid());
        var ranks = ChallengeRules.Ranks(ChallengeMetric.BestTime, [Score(slow, 12.5), Score(fast, 11.2)]);
        Assert.Equal((1, 2), (ranks[fast], ranks[slow]));
    }

    [Theory]
    [InlineData(ChallengeMetric.Laps, 99, 0)]
    [InlineData(ChallengeMetric.Laps, 100, 1)]
    [InlineData(ChallengeMetric.Laps, 700, 3)]
    [InlineData(ChallengeMetric.BestTime, 501, 0)]
    [InlineData(ChallengeMetric.BestTime, 500, 1)]
    [InlineData(ChallengeMetric.BestTime, 99, 3)]
    public void GoalLevel_IsTheHighestReached(ChallengeMetric metric, double score, int expected)
    {
        double[] targets = metric == ChallengeMetric.BestTime ? [500, 250, 100] : [100, 250, 500];
        Assert.Equal(expected, ChallengeRules.GoalLevel(metric, score, targets.Select((target, index) => (index + 1, target))));
    }

    [Fact]
    public void Normalize_OrdersGoalsFromEasiest()
    {
        Assert.Equal([100, 250, 500], ChallengeRules.Normalize(ChallengesApiTests.Draft() with { Goals = [500, 100, 250, 100] }, out _)!.Goals);
        var time = ChallengesApiTests.Draft() with { Metric = ChallengeMetric.BestTime, StatisticsItemId = FakeStatistics.Item, Goals = [11, 13, 12] };
        Assert.Equal([13, 12, 11], ChallengeRules.Normalize(time, out _)!.Goals);
    }

    [Fact]
    public void Normalize_NamesEveryField()
    {
        var draft = ChallengesApiTests.Draft() with
        {
            English = new(" ", null), FacilityIds = [], Metric = ChallengeMetric.BestTime, Goals = [1, 2, 3, 4], TimeZone = "Nowhere",
            To = ChallengesApiTests.Draft().From, SettlingHours = -1
        };
        Assert.Null(ChallengeRules.Normalize(draft, out var errors));
        Assert.Equal(["english.name", "facilityIds", "goals", "settlingHours", "statisticsItemId", "timeZone", "to"], errors.Keys.Order(StringComparer.Ordinal));
        Assert.Null(ChallengeRules.Normalize(ChallengesApiTests.Draft() with { Goals = [1.5] }, out errors));
        Assert.Equal(["goals"], errors.Keys);
        Assert.Null(ChallengeRules.Normalize(ChallengesApiTests.Draft() with { To = ChallengesApiTests.Draft().From.AddDays(371) }, out errors));
        Assert.Equal([ChallengeFieldCodes.TooLong], errors["to"]);
    }

    [Fact]
    public void TeamScore_AddsUpAveragesAndLetsTiesCount()
    {
        var (a, b, c, idle) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        (Guid, double)[] laps = [(a, 30), (b, 20), (c, 20), (idle, 0)];
        var total = ChallengeRules.TeamScore(ChallengeMetric.Laps, ChallengeTeamRule.Total, null, laps)!.Value;
        Assert.Equal((70, false), (total.Score, total.Counted.Contains(idle)));
        var best = ChallengeRules.TeamScore(ChallengeMetric.Laps, ChallengeTeamRule.BestMembers, 2, laps)!.Value;
        Assert.Equal((50, 3), (best.Score, best.Counted.Count));
        Assert.Equal(30, ChallengeRules.TeamScore(ChallengeMetric.Laps, ChallengeTeamRule.BestMembers, 2, laps[..1])!.Value.Score);
        Assert.Null(ChallengeRules.TeamScore(ChallengeMetric.BestTime, ChallengeTeamRule.BestMembers, 2, [(a, 11)]));
        Assert.Null(ChallengeRules.TeamScore(ChallengeMetric.Laps, ChallengeTeamRule.Total, null, laps[3..]));
    }

    [Fact]
    public void Normalize_ChecksTheTeamRules()
    {
        var draft = ChallengesApiTests.Draft() with { Enrolment = ChallengeEnrolment.Join };
        Assert.Null(ChallengeRules.Normalize(draft with { Teams = new(ChallengeTeamRule.Total, 4, 6, true) }, out _)!.Teams!.BestMembers);
        Assert.Null(ChallengeRules.Normalize(draft with { Enrolment = ChallengeEnrolment.Everyone, Teams = new(ChallengeTeamRule.BestMembers, 7, 6, true) }, out var errors));
        Assert.Equal(["enrolment", "teams.bestMembers"], errors.Keys.Order());
        Assert.Null(ChallengeRules.Normalize(draft with { Metric = ChallengeMetric.BestTime, StatisticsItemId = FakeStatistics.Item, Goals = [], Teams = new(ChallengeTeamRule.Total, null, 101, true) }, out errors));
        Assert.Equal(["teams.maximumMembers", "teams.rule"], errors.Keys.Order());
        var teams = new ChallengeTeamRulesDTO(ChallengeTeamRule.Total, null, 6, true, [300, 100, 300]);
        Assert.Equal([100, 300], ChallengeRules.Normalize(draft with { Teams = teams }, out _)!.Teams!.Goals!);
        Assert.Null(ChallengeRules.Normalize(draft with { Teams = teams with { Goals = [1.5] } }, out errors));
        Assert.Equal(["teams.goals"], errors.Keys);
        Assert.True(ChallengeRules.SameRules(draft with { Teams = teams }, draft with { Teams = teams with { Goals = [300, 100, 300] } }));
        Assert.False(ChallengeRules.SameRules(draft with { Teams = teams }, draft with { Teams = teams with { Goals = [] } }));
    }

    private static RiderScore Score(Guid id, double score, bool isPublic = true) => new(id, score, null, null, null, isPublic);
}
