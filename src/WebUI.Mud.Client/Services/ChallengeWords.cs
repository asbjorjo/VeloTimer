using System.Globalization;
using Microsoft.Extensions.Localization;
using VeloTime.Module.Challenges.Interface;
using VeloTime.WebUI.Mud.Client.Components.Ui;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>How the challenge pages word names, states, scores and field errors.</summary>
public static class ChallengeWords
{
    /// <summary>The name in the page's language.</summary>
    public static string Name(string english, string norwegian) => CultureInfo.CurrentUICulture.Name == "nb-NO" ? norwegian : english;

    public static StatusTone Tone(ChallengeState state) => state switch
    {
        ChallengeState.Upcoming => StatusTone.Info,
        ChallengeState.Running => StatusTone.Live,
        ChallengeState.Settling => StatusTone.Warning,
        ChallengeState.Final => StatusTone.Success,
        _ => StatusTone.Neutral
    };

    /// <summary>A score or goal with its unit.</summary>
    public static string Score(IStringLocalizer L, EffectiveDisplaySettings display, ChallengeMetric metric, double score) => metric switch
    {
        ChallengeMetric.Laps => L[score == 1 ? "ChallengesLapValue" : "ChallengesLapsValue", score.ToString("N0", display.NumberCulture)],
        ChallengeMetric.ActiveDays => L[score == 1 ? "ChallengesDayValue" : "ChallengesDaysValue", score.ToString("N0", display.NumberCulture)],
        ChallengeMetric.Distance => display.Distance(score, "N0"),
        _ => display.Duration(TimeSpan.FromSeconds(score))
    };

    public static string Name(RiderChallengeDTO challenge) => Name(challenge.English.Name, challenge.Norwegian.Name);

    /// <summary>What it counts; a best time names the distance.</summary>
    public static string Metric(IStringLocalizer L, ChallengeMetric metric, string? itemName) =>
        metric == ChallengeMetric.BestTime && itemName is not null ? $"{L[$"ChallengesMetric{metric}"]}, {itemName}" : L[$"ChallengesMetric{metric}"];

    public static string Where(IStringLocalizer L, RiderChallengeDTO challenge) => challenge.AllFacilities ? L["ChallengesAllFacilities"]
        : challenge.Facilities.Count > 2 ? L["ChallengesFacilityCount", challenge.Facilities.Count] : string.Join(", ", challenge.Facilities.Select(f => f.Name));

    /// <summary>The period in the challenge's own zone: whole days by their first and last date.</summary>
    public static string Period(EffectiveDisplaySettings display, DateTimeOffset from, DateTimeOffset to, string timeZone)
    {
        var local = ChallengeEditorDraft.InZone(display, timeZone);
        var (start, end) = (local.Local(from), local.Local(to));
        if (start.TimeOfDay != TimeSpan.Zero || end.TimeOfDay != TimeSpan.Zero) return $"{local.ShortTimestamp(from)} – {local.ShortTimestamp(to)}";
        var (first, last) = (start.ToString("d", local.DateTimeCulture), end.AddDays(-1).ToString("d", local.DateTimeCulture));
        return first == last ? first : $"{first} – {last}";
    }

    /// <summary>What happens next, or what became of it.</summary>
    public static string Next(IStringLocalizer L, EffectiveDisplaySettings display, RiderChallengeDTO challenge)
    {
        var local = ChallengeEditorDraft.InZone(display, challenge.TimeZone);
        return challenge.State switch
        {
            ChallengeState.Upcoming => L["ChallengesNextUpcoming", local.ShortTimestamp(challenge.From)],
            ChallengeState.Running => L["ChallengesNextRunning", local.ShortTimestamp(challenge.To)],
            ChallengeState.Settling when challenge.SettlesAt is { } settles && settles > DateTimeOffset.UtcNow => L["ChallengesNextSettling", local.ShortTimestamp(settles)],
            ChallengeState.Settling => L["ChallengeBeingChecked"],
            ChallengeState.Final when challenge.FinalAt is { } final => L["ChallengesNextFinal", local.ShortTimestamp(final)],
            ChallengeState.Cancelled => L["ChallengesNextCancelled"],
            _ => ""
        };
    }

    /// <summary>How far it is to the nearest place ahead, or null for the leader and a rider without a rank.</summary>
    public static string? ToNextPlace(IStringLocalizer L, EffectiveDisplaySettings display, RiderChallengeDTO challenge) =>
        challenge.Progress is { Score: { } score, NextRank: { } rank, NextRankScore: { } ahead }
            ? L["ChallengeBehindPlace", Gap(L, display, challenge.Metric, ahead - score), rank].Value : null;

    /// <summary>How far it is to the easiest goal not reached yet, or null when there is none.</summary>
    public static string? ToNextGoal(IStringLocalizer L, EffectiveDisplaySettings display, RiderChallengeDTO challenge)
    {
        if (challenge.Progress is not { } progress || progress.GoalLevel >= challenge.Goals.Count) return null;
        var goal = challenge.Goals[progress.GoalLevel];
        // Without a time yet, "to go" means nothing: the goal itself says it.
        return progress.Score is null && challenge.Metric == ChallengeMetric.BestTime
            ? L["ChallengeGoalIs", progress.GoalLevel + 1, Score(L, display, challenge.Metric, goal)]
            : L["ChallengeToGoal", Gap(L, display, challenge.Metric, goal - (progress.Score ?? 0)), progress.GoalLevel + 1];
    }

    /// <summary>How far the rider's team is to the easiest of its goals not reached yet, or null when there is none.</summary>
    public static string? ToNextTeamGoal(IStringLocalizer L, EffectiveDisplaySettings display, RiderChallengeDTO challenge)
    {
        if (challenge.Progress?.Team is not { } team || challenge.Teams?.Goals is not { } goals || team.GoalLevel >= goals.Count) return null;
        var goal = goals[team.GoalLevel];
        return team.Score is null && challenge.Metric == ChallengeMetric.BestTime
            ? L["ChallengeTeamGoalIs", team.GoalLevel + 1, Score(L, display, challenge.Metric, goal)]
            : L["ChallengeToTeamGoal", Gap(L, display, challenge.Metric, goal - (team.Score ?? 0)), team.GoalLevel + 1];
    }

    private static string Gap(IStringLocalizer L, EffectiveDisplaySettings display, ChallengeMetric metric, double difference)
    {
        var gap = Math.Abs(difference);
        return metric switch
        {
            ChallengeMetric.BestTime when gap < 60 => $"{gap.ToString("0.000", display.NumberCulture)} s",
            ChallengeMetric.Distance => display.Distance(Math.Ceiling(gap), "N0"),
            _ => Score(L, display, metric, gap)
        };
    }

    /// <summary>What a trophy is for; with <paramref name="team"/> the team it was won with.</summary>
    public static string Trophy(IStringLocalizer L, ChallengeTrophyKind kind, int level, string? team = null)
    {
        var name = kind is ChallengeTrophyKind.Goal or ChallengeTrophyKind.TeamGoal ? L["ChallengesGoalLevel", level] : L[$"ChallengesPlace{level}"];
        return team is null ? name : L["ChallengeTrophyWithTeam", name.Value, team];
    }

    /// <summary>How a team's score comes about.</summary>
    public static string TeamRule(IStringLocalizer L, ChallengeMetric metric, ChallengeTeamRulesDTO teams) =>
        teams.Rule == ChallengeTeamRule.Total ? L["ChallengeTeamRuleTotal"]
        : L[metric == ChallengeMetric.BestTime ? "ChallengeTeamRuleAverage" : "ChallengeTeamRuleBest", teams.BestMembers ?? 1];

    /// <summary>The message under a field, by its path and <see cref="ChallengeFieldCodes"/> value.</summary>
    public static string FieldError(IStringLocalizer L, string field, string code) => (field, code) switch
    {
        ("facilityIds", ChallengeFieldCodes.Required) => L["ChallengesFacilitiesRequired"],
        ("facilityIds", ChallengeFieldCodes.TooMany) => L["ChallengesFacilitiesTooMany", ChallengeLimits.MaximumFacilities],
        ("facilityIds", ChallengeFieldCodes.OtherSport) => L["ChallengesFacilitiesOtherSport"],
        ("facilityIds", ChallengeFieldCodes.NotFound) => L["ChallengesFacilitiesNotFound"],
        ("statisticsItemId", ChallengeFieldCodes.NotFound) => L["ChallengesItemNotFound"],
        ("to", ChallengeFieldCodes.EndsBeforeStart) => L["ChallengesEndsBeforeStart"],
        ("to", ChallengeFieldCodes.TooLong) => L["ChallengesPeriodTooLong", ChallengeLimits.MaximumDays],
        ("goals" or "teams.goals", _) => L["ChallengesGoalsInvalid"],
        ("timeZone", _) => L["DisplaysTimeZoneInvalid"],
        ("settlingHours", _) => L["ChallengesSettlingInvalid", ChallengeLimits.MaximumSettlingHours],
        ("from", ChallengeFieldCodes.AlreadyStarted) => L["ChallengesTeamsAlreadyStarted"],
        ("teams", _) => L["ChallengesTeamsInUse"],
        ("teams.maximumMembers", ChallengeFieldCodes.TooFew) => L["ChallengesTeamsTooSmall"],
        ("teams.maximumMembers", _) => L["ChallengesTeamSizeInvalid", ChallengeLimits.MinimumTeamSize, ChallengeLimits.MaximumTeamSize],
        ("teams.bestMembers", _) => L["ChallengesTeamBestInvalid"],
        ("teams.rule", _) => L["ChallengesTeamRuleInvalid"],
        ("name", ChallengeFieldCodes.Taken) => L["ChallengeTeamNameTaken"],
        ("name", ChallengeFieldCodes.TooLong) => L["ChallengesTooLong", ChallengeLimits.MaximumTeamNameLength],
        ("enrolment", ChallengeFieldCodes.NeedsJoining) => L["ChallengesTeamsNeedJoining"],
        ("enrolment", ChallengeFieldCodes.AlreadyEnded) => L["ChallengesAlreadyEnded"],
        (_, ChallengeFieldCodes.Required) => L["RequiredError"],
        (_, ChallengeFieldCodes.TooLong) => L["ChallengesTooLong", field.EndsWith("description", StringComparison.Ordinal)
            ? ChallengeLimits.MaximumDescriptionLength : ChallengeLimits.MaximumNameLength],
        _ => L["ChallengesFieldInvalid"]
    };
}
