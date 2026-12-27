using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The editor for periods left off leaderboards: wall-clock times at the facility, UTC on the wire.</summary>
public sealed class LeaderboardExclusionDraftTests
{
    private static readonly EffectiveDisplaySettings Oslo =
        EffectiveDisplaySettings.Create(new DisplayPreferenceDTO("m", "km/h", "browser", null), "Europe/Oslo", "en-GB");
    // 23:30 UTC is already the next day at the facility.
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 23, 30, 0, TimeSpan.Zero);

    [Fact]
    public void NewPeriod_IsOnTheFacilitysDayAndNeedsReasonAndTimes()
    {
        var draft = LeaderboardExclusionDraft.New(Now, Oslo);
        Assert.Equal(new DateTime(2026, 12, 27), draft.Start.Date);
        Assert.Null(draft.Build(Oslo, out var errors));
        Assert.Equal(["endsAtUtc", "reason", "startsAtUtc"], errors.Keys.Order());
        Assert.All(errors.Values, key => Assert.Equal("RequiredError", key));
    }

    [Fact]
    public void Build_ConvertsFacilityTimesToUtcAndTrimsTheReason()
    {
        var draft = LeaderboardExclusionDraft.New(Now, Oslo);
        draft.Reason = " Winter Cup ";
        draft.Start.Time = new(18, 0, 0);
        draft.End.Time = new(21, 30, 0);
        Assert.Equal(new SaveLeaderboardExclusionDTO(LeaderboardExclusionKind.Race, "Winter Cup",
            new(2026, 12, 27, 17, 0, 0, TimeSpan.Zero), new(2026, 12, 27, 20, 30, 0, TimeSpan.Zero)), draft.Build(Oslo, out var errors));
        Assert.Empty(errors);
    }

    [Fact]
    public void Build_NamesAnEndBeforeTheStartAndAPeriodThatIsTooLong()
    {
        var draft = LeaderboardExclusionDraft.New(Now, Oslo);
        draft.Reason = "Winter Cup";
        draft.Start.Time = new(18, 0, 0);
        draft.End.Time = new(17, 0, 0);
        Assert.Null(draft.Build(Oslo, out var errors));
        Assert.Equal("LeaderboardExclusionEndBeforeStart", Assert.Single(errors).Value);
        draft.End.Date = draft.End.Date!.Value.AddDays(40);
        Assert.Null(draft.Build(Oslo, out errors));
        Assert.Equal("LeaderboardExclusionTooLongPeriod", Assert.Single(errors).Value);
    }

    [Fact]
    public void Build_ReportsATimeThatDoesNotExistAtTheFacility()
    {
        var draft = LeaderboardExclusionDraft.New(Now, Oslo);
        draft.Reason = "Night race";
        draft.Start.Date = draft.End.Date = new DateTime(2027, 3, 28); // clocks go from 02:00 to 03:00
        draft.Start.Time = new(2, 30, 0);
        draft.End.Time = new(5, 0, 0);
        Assert.Null(draft.Build(Oslo, out var errors));
        Assert.Equal(("startsAtUtc", "LocalTimeGap"), (Assert.Single(errors).Key, errors["startsAtUtc"]));
    }

    [Fact]
    public void MovingTheStartPastTheEnd_TakesTheEndDateAlong()
    {
        var draft = LeaderboardExclusionDraft.New(Now, Oslo);
        draft.Start.Date = new DateTime(2027, 1, 9);
        draft.StartChanged();
        Assert.Equal(new DateTime(2027, 1, 9), draft.End.Date);
        draft.End.Date = new DateTime(2027, 1, 10);
        draft.StartChanged();
        Assert.Equal(new DateTime(2027, 1, 10), draft.End.Date);
    }

    [Fact]
    public void AnUntouchedPeriod_SavesTheExactStoredInstants()
    {
        var stored = new LeaderboardExclusionDTO(Guid.NewGuid(), Guid.NewGuid(), LeaderboardExclusionKind.Other, "Testing",
            // The second 02:15 of the night the clocks go back.
            new(2026, 10, 25, 1, 15, 0, TimeSpan.Zero), new(2026, 10, 25, 4, 0, 0, TimeSpan.Zero), Now, Now);
        Assert.Equal(new SaveLeaderboardExclusionDTO(stored.Kind, stored.Reason, stored.StartsAtUtc, stored.EndsAtUtc),
            LeaderboardExclusionDraft.From(stored, Oslo).Build(Oslo, out _));
    }
}
